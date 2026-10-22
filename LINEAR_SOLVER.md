# PCG / Jacobi の独立化

## API

```csharp
// サイズが決まったときに一度確保する。
var solver = new GpuLinearSolver(numberOfUnknowns);

// A, x, b はGPU上にある。xには初期値を入れておく。
solver.Solve(A, x, b, iterations, LinearSolverMethod.Pcg);
// 同じAとb、同じ初期値で比較する場合：
solver.Solve(A, x, b, iterations, LinearSolverMethod.Jacobi);
```

`x`は渡したComputeBuffer内で更新する。メソッドが戻った時点でCPU配列に答えが入っているという意味ではなく、GPUに計算を投入したという意味。通常は後続のG2PがそのままGPUで読む。Solve内にGetData、CPU同期、GPUバッファの確保はない。

比較時には各解法の前に**同じ初期値をxへ設定**する。APIC側は従来通り、各ステップのClearApicGridで圧力をゼロにしている。汎用ソルバはゼロ初期値を仮定しない。

### Aを何として渡すか

`IGpuLinearOperator` は以下の3つだけを公開する。

- `Count`：未知数の個数
- `Multiply(input, output)`：GPU上で `output = A * input`
- `ExtractDiagonal(output)`：GPU上で `output = diag(A)`

PCGの内部は、粒子、地形、SWE、座標軸、境界条件を知らない。別の行列形式を使う場合はこのインターフェースを実装すればよい。

今回の `GpuStencilMatrix` は、対称な7点ステンシルを1セル当たり `float4`（対角、+x、+y、+z）で保持する。負方向の係数は隣のセルから読む。N×Nの密行列を確保する方式ではない。64³セルで係数バッファは4MiB。

## ファイルの役割

| ファイル | 内容 |
| --- | --- |
| `GpuLinearSolver.cs` | 数式順のC#実行手順、作業バッファの所有、PCG/Jacobi切り替え |
| `PCG.compute` | r、z、p、xの更新とα、βの計算。Jacobiのベクトル更新も含む |
| `DotProduct.compute` | 任意の2つのfloatベクトルの内積。流体マスクに依存しない |
| `IGpuLinearOperator.cs` | 行列演算の契約 |
| `GpuStencilMatrix.cs` / `Resources/LinearSolvers/StencilMatrix.compute` | 対称ステンシルの行列積と対角抽出 |
| `ApicPressureSolver.cs` | 流体から線形問題を作り、汎用ソルバに渡すアダプター |
| `ApicPressureSystem.hlsl` | セル分類と圧力行列の組み立て。APICSolver.computeからinclude |

`Resources/LinearSolvers/PCG.compute` と `DotProduct.compute` は、Resources.Load用の入口。数式の実装は `Assets/Scripts/Solvers/LinearAlgebra` 側にあり、二重管理しない。新たなInspectorへのシェーダーのアタッチは不要。

## 数式と変数

PCGは**対称正定値行列A**を対象にする。一般の行列を何でも解けるわけではない。今回はJacobi前処理 `M=diag(A)` を使う。`diagonal`には対角成分そのものを保存し、逆数との混同を避ける。

```text
r = b - Ax
z = r / diagonal
p = z
rho = dot(r,z)

反復：
    q = Ap
    alpha = rho / dot(p,q)
    x = x + alpha*p
    r = r - alpha*q
    z = r / diagonal
    rhoNew = dot(r,z)
    beta = rhoNew / rho
    rho = rhoNew
    p = z + beta*p
```

流体の「圧力」はx。PCGのpは「探索方向」。この二つを同じ記号として扱わない。

`rho`は `dot(r,z)` であり、前処理がある場合は単純な `dot(r,r)` ではない。内積処理では `dot(a,b)` と `dot(a,a)` を一緒に求め、後者を残差ノルムの判定に使う。

PCGの停止条件は `||r|| <= max(AbsoluteTolerance, RelativeTolerance * ||r_initial||)`。GPU側に収束／計算破綻の状態を保持し、以降の解更新を停止する。ただしCPUは固定回数のDispatchを投入するため、収束後の全Dispatchを省略する最適化はまだしていない。

PCG内部のスカラーバッファには、順にrho、alpha、beta、閾値の二乗、状態を保持する。状態は0=反復中（上限到達を含む）、1=収束、2=非正の分母・非有限値などの破綻。この情報はPCG時だけ有効。未使用だった外部診断用の公開プロパティは削除し、バッファはソルバ内部だけで使う。

基礎となるアルゴリズムとSPDの条件：[Netlib — Conjugate Gradient](https://www.netlib.org/linalg/old_html_templates/subsection2.6.3.1.html)。

## Jacobiとの違い

Jacobiは各反復で以下を計算する。

```text
q = Ax
x = x + omega * (b-q) / diagonal
```

`omega=1`が通常のJacobi。A*xを先に別Dispatchで求めるため、更新前のxが全セルで揃った状態になる。xを同時に読み書きするGauss–Seidel風の競合は起こさない。

同じSPD行列でも通常のJacobiが常に収束するわけではない。今回の流体用行列は正の対角補正を持つ弱対角優位のラプラシアンで、対応する条件を満たす。外部の独自Aを渡す場合は、PCGのSPD条件だけでJacobiの収束まで保証されたと考えないこと。

Jacobiは指定回数だけ実行し、PCG用のToleranceは使わない。同じ反復回数で同じ精度になるわけではない。

## 流体側の方程式と境界

既存の右辺のスケーリングを維持する。

```text
A ≈ -dx² * Laplacian
x = 圧力
b = -dx² / dt * div(u*) * theta
```

thetaは既存のSWEとの境界係数。

- 粒子のある非地形セルを未知数にする。
- 空気セルの圧力は0（Dirichlet）。その面は対角成分に+1する。
- 地形と計算領域の外側は圧力差0（同次Neumann）。その面は対角に加えない。
- 非未知数の行は対角1、右辺0とし、隣接未知数との係数は0。
- 流体同士の係数は対称に-1。行列積と対角成分を同じ係数から取得する。

従来は行列積の中心係数と前処理の対角係数が境界で一致していなかった。今回は同一のAをPCGとJacobiに渡す。

### 閉領域への対角補正

空気と接しない閉じた水の塊は、Neumann条件だけだと圧力の定数成分が決まらず、行列が特異になる。今回は `DiagonalShift`（既定1e-4）を未知数の対角へ加える。

これはゼロ除算をごまかす定数ではなく、**解くAそのものを少し変更する正則化**。PCGとJacobiの両方に同じ値を使う。将来、圧力の基準点や連結成分ごとの零空間処理を導入すれば、この近似を置き換えられる。

## 速度への影響

独立化のためのCPU読み戻しは不要。ただし、読みやすさと再利用性を優先した今回の実装が、旧コードより必ず速いとは言えない。

- 反復の前にセル分類とAの係数を作る。反復中の地形判定は不要。
- zを明示的に保持するため、ベクトル用メモリと前処理のDispatchが増える。
- 内積はgroupsharedで集計した後、多段リダクションで縮約する。共有のfloat atomicは使わないが、縮約のDispatchは増える。
- 64³未知数ではPCGの1反復は12 Dispatch、Jacobiは2 Dispatch。初期化と最終残差の計算は別。
- 最後に必ず真の残差 `b-Ax` を求める。PCGの再帰更新したrだけを比較指標にしない。
- サイズが同じ間はバッファを再利用する。

高速化する場合、数式に対応するAPIを保ったままベクトル処理の融合、リダクションの融合、収束後の間接Dispatch、活動セル限定などを行える。今回はそれらを混ぜず、正しい比較の土台を作った。

## Unityでの切り替えと計測

Ocean → SimulationManager → シミュレーション設定 → **Pressure → Method** で Pcg / Jacobi を選ぶ。Iterationsは双方で使う。JacobiRelaxationはJacobiだけ、ToleranceはPCGだけに使う。

Profile指定時はProfile内のPressureを編集する。再生開始、またはRestartで反映する。Restartは状態を初期化するので、同じ操作条件で比較する。

CSVに `pressure_solver` と `pressure_iterations` を追加した。既存の `pressure_residual_abs_mean` は、両解法とも今回解いたAに対する真の残差を使う。旧CSVとはAの定義と残差の取り方に差があるため、数値をそのまま同じ条件の比較としない。

## 残る物理モデルの課題

**Ax=bの残差が小さくても、速度場の発散が十分に小さいとは限らない。** 現在のDivergenceとG2Pは中央差分を使い、G2Pには圧力の非負クランプも残る。これらは今回の7点ラプラシアンと厳密に対応した投影演算ではない。

この段階では線形ソルバを完成させ、既存の速度補正は大きく変更していない。将来はDとGの離散化、境界、SWEとの整合を揃えてA=-DGを構成することが次の課題になる。

## 検証

`Assets/Scripts/Editor/Checks/LinearSolverChecks.cs` にGPU上の既知解テストを追加した。3、513、65,793未知数でPCG、Jacobi、非ゼロ初期値、ゼロ右辺、既に正解の初期値、真の残差、多段リダクションを確認する。2×2×2の閉領域で、流体側の対角・隣接係数もCPUで計算した期待値と照合する。

Core整理時の再確認では、既知解テストは通過したが、圧力行列の対角成分で期待値3.01に対し6.01が返る不一致を確認した。この圧力チェックはセッションの接続・寿命チェックから分離して残している。今回、計算側のHLSLは変更していない。

既存の隔離Unityテストにも接続し、セッションの生成・再生成・計測読み戻しを確認する。テストでのみGetDataを使用する。

MainSceneの見た目とフルサイズの速度比較は別途必要。PCGとJacobiのどちらが速いかはまだ結論を出していない。
