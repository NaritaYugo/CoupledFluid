#ifndef REIMU_APIC_GRID_FIELDS_INCLUDED
#define REIMU_APIC_GRID_FIELDS_INCLUDED

// APIC grid coordinates are measured from GetAPICOrigin() in units of _dxApic.
// A cell center is at (i + 0.5, j + 0.5, k + 0.5). Face positions differ
// only by their offsets; the storage dimensions include the extra face.
// These types are independent of SWE. Convert world positions before calling.

float ApicQuadraticWeight(float distanceFromSample)
{
    float distance = abs(distanceFromSample);
    if (distance < 0.5f) return 0.75f - distance * distance;
    if (distance < 1.5f) {
        float shoulder = 1.5f - distance;
        return 0.5f * shoulder * shoulder;
    }
    return 0.0f;
}

float3 ApicGridPosition(float3 worldPosition, float3 gridOrigin, float cellSize)
{
    return (worldPosition - gridOrigin) / cellSize;
}

// An integer texture stores the sum of mass * interpolation weight. Use this
// for cell occupancy; each face has its own separate normalization weight.
struct ApicScalarScatter3D
{
    RWTexture3D<int> tex;
    int3 dimensions;
    float3 offset;

    void Add(float3 gridPosition, float value, float atomicScale)
    {
        float3 coordinate = gridPosition - offset;
        int3 baseIndex = (int3)floor(coordinate + 0.5f);

        [unroll] for (int z = -1; z <= 1; z++) {
            [unroll] for (int y = -1; y <= 1; y++) {
                [unroll] for (int x = -1; x <= 1; x++) {
                    int3 index = baseIndex + int3(x, y, z);
                    float3 d = coordinate - index;
                    float weight = ApicQuadraticWeight(d.x)
                        * ApicQuadraticWeight(d.y) * ApicQuadraticWeight(d.z);
                    int fixedValue = (int)round(value * weight * atomicScale);
                    if (fixedValue != 0)
                        InterlockedAdd(tex[clamp(index, 0, dimensions - 1)], fixedValue);
                }
            }
        }
    }
};

// APIC P2G: sum m*w and m*w*(v + C*(x_face-x_particle)). C and the
// displacement use grid units, matching the existing particle representation.
struct ApicFaceScatter3D
{
    RWTexture3D<int> momentum;
    RWTexture3D<int> weight;
    int3 dimensions;
    float3 offset;
    int component;

    void Add(float3 gridPosition, float mass, float3 velocity,
        float3 affineRow, float atomicScale)
    {
        float3 coordinate = gridPosition - offset;
        int3 baseIndex = (int3)floor(coordinate + 0.5f);

        [unroll] for (int z = -1; z <= 1; z++) {
            [unroll] for (int y = -1; y <= 1; y++) {
                [unroll] for (int x = -1; x <= 1; x++) {
                    int3 index = baseIndex + int3(x, y, z);
                    float3 d = coordinate - index;
                    float interpolationWeight = ApicQuadraticWeight(d.x)
                        * ApicQuadraticWeight(d.y) * ApicQuadraticWeight(d.z);
                    float weightedMass = mass * interpolationWeight;
                    int fixedWeight = (int)round(weightedMass * atomicScale);
                    if (fixedWeight == 0) continue;

                    int3 storageIndex = clamp(index, 0, dimensions - 1);
                    float3 faceDisplacement = offset + storageIndex - gridPosition;
                    float faceVelocity = velocity[component] + dot(affineRow, faceDisplacement);
                    int fixedMomentum = (int)round(weightedMass * faceVelocity
                        * atomicScale);
                    InterlockedAdd(weight[storageIndex], fixedWeight);
                    if (fixedMomentum != 0)
                        InterlockedAdd(momentum[storageIndex], fixedMomentum);
                }
            }
        }
    }
};

struct ApicFaceScatterFields3D
{
    RWTexture3D<int> xMomentum, yMomentum, zMomentum;
    RWTexture3D<int> xWeight, yWeight, zWeight;
    int3 cellResolution;

    void Add(float3 gridPosition, float mass, float3 velocity,
        float3 affineX, float3 affineY, float3 affineZ, float atomicScale)
    {
        ApicFaceScatter3D x = { xMomentum, xWeight,
            cellResolution + int3(1, 0, 0), float3(0.0f, 0.5f, 0.5f), 0 };
        ApicFaceScatter3D y = { yMomentum, yWeight,
            cellResolution + int3(0, 1, 0), float3(0.5f, 0.0f, 0.5f), 1 };
        ApicFaceScatter3D z = { zMomentum, zWeight,
            cellResolution + int3(0, 0, 1), float3(0.5f, 0.5f, 0.0f), 2 };
        x.Add(gridPosition, mass, velocity, affineX, atomicScale);
        y.Add(gridPosition, mass, velocity, affineY, atomicScale);
        z.Add(gridPosition, mass, velocity, affineZ, atomicScale);
    }
};

struct ApicScalarField3D
{
    Texture3D<float> tex;
    int3 dimensions;
    float3 offset;

    float Get(int3 index)
    {
        return tex.Load(int4(clamp(index, 0, dimensions - 1), 0));
    }

    float Sample(float3 gridPosition)
    {
        float3 coordinate = gridPosition - offset;
        int3 baseIndex = (int3)floor(coordinate + 0.5f);
        float value = 0.0f;
        float totalWeight = 0.0f;
        [unroll] for (int z = -1; z <= 1; z++) {
            [unroll] for (int y = -1; y <= 1; y++) {
                [unroll] for (int x = -1; x <= 1; x++) {
                    int3 index = baseIndex + int3(x, y, z);
                    float3 d = coordinate - index;
                    float weight = ApicQuadraticWeight(d.x)
                        * ApicQuadraticWeight(d.y) * ApicQuadraticWeight(d.z);
                    value += Get(index) * weight;
                    totalWeight += weight;
                }
            }
        }
        return totalWeight > 0.0f ? value / totalWeight : 0.0f;
    }

    void SampleAffine(float3 gridPosition, out float value, out float3 affineRow)
    {
        float3 coordinate = gridPosition - offset;
        int3 baseIndex = (int3)floor(coordinate + 0.5f);
        value = 0.0f;
        affineRow = 0.0f;
        float totalWeight = 0.0f;
        [unroll] for (int z = -1; z <= 1; z++) {
            [unroll] for (int y = -1; y <= 1; y++) {
                [unroll] for (int x = -1; x <= 1; x++) {
                    int3 index = baseIndex + int3(x, y, z);
                    float3 displacement = index - coordinate;
                    float weight = ApicQuadraticWeight(displacement.x)
                        * ApicQuadraticWeight(displacement.y)
                        * ApicQuadraticWeight(displacement.z);
                    float sampleValue = Get(index);
                    value += weight * sampleValue;
                    affineRow += weight * sampleValue * displacement;
                    totalWeight += weight;
                }
            }
        }
        if (totalWeight > 0.0f) {
            value /= totalWeight;
            // Quadratic B-spline's interior second moment is 1/4 cell^2.
            affineRow *= 4.0f / totalWeight;
        }
    }
};

struct ApicFaceVelocityFields3D
{
    Texture3D<float> x, y, z;
    int3 cellResolution;

    float3 Sample(float3 gridPosition)
    {
        ApicScalarField3D xField = { x, cellResolution + int3(1, 0, 0),
            float3(0.0f, 0.5f, 0.5f) };
        ApicScalarField3D yField = { y, cellResolution + int3(0, 1, 0),
            float3(0.5f, 0.0f, 0.5f) };
        ApicScalarField3D zField = { z, cellResolution + int3(0, 0, 1),
            float3(0.5f, 0.5f, 0.0f) };
        return float3(xField.Sample(gridPosition), yField.Sample(gridPosition),
            zField.Sample(gridPosition));
    }

    void SampleAffine(float3 gridPosition, out float3 velocity,
        out float3 affineX, out float3 affineY, out float3 affineZ)
    {
        ApicScalarField3D xField = { x, cellResolution + int3(1, 0, 0),
            float3(0.0f, 0.5f, 0.5f) };
        ApicScalarField3D yField = { y, cellResolution + int3(0, 1, 0),
            float3(0.5f, 0.0f, 0.5f) };
        ApicScalarField3D zField = { z, cellResolution + int3(0, 0, 1),
            float3(0.5f, 0.5f, 0.0f) };
        float vx, vy, vz;
        xField.SampleAffine(gridPosition, vx, affineX);
        yField.SampleAffine(gridPosition, vy, affineY);
        zField.SampleAffine(gridPosition, vz, affineZ);
        velocity = float3(vx, vy, vz);
    }

    float Divergence(int3 cell, float cellSize)
    {
        ApicScalarField3D xField = { x, cellResolution + int3(1, 0, 0),
            float3(0.0f, 0.0f, 0.0f) };
        ApicScalarField3D yField = { y, cellResolution + int3(0, 1, 0),
            float3(0.0f, 0.0f, 0.0f) };
        ApicScalarField3D zField = { z, cellResolution + int3(0, 0, 1),
            float3(0.0f, 0.0f, 0.0f) };
        return (xField.Get(cell + int3(1, 0, 0)) - xField.Get(cell)
            + yField.Get(cell + int3(0, 1, 0)) - yField.Get(cell)
            + zField.Get(cell + int3(0, 0, 1)) - zField.Get(cell)) / cellSize;
    }
};

#endif
