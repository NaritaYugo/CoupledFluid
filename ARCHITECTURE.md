# REIMU の C# 設計

## ファイル配置

| フォルダ | 責務 |
| --- | --- |
| `Assets/Scripts/Core` | Unityの入口、連成の実行順、セッション内の共有状態 |
| `Assets/Scripts/Core/Settings` | シミュレーション設定、共通プリセット |
| `Assets/Scripts/Core/Gpu` | GPUリソースの生成・解放、共通のカーネル取得 |
| `Assets/Scripts/Input` | 操作データと、マウスから操作データへの変換 |
| `Assets/Scripts/Debugging` | ゲームビューのデバッグパネルと一時停止 |
| `Assets/Scripts/Diagnostics` | 全体のCSV計測と非同期GPU読み戻し |
| `Assets/Scripts/Environment` | 地形取得とシミュレーション領域への反映 |
| `Assets/Scripts/Solvers/Apic` | APIC、圧力問題の組み立て、粒子型、カーネル一覧 |
| `Assets/Scripts/Solvers/Swe` | SWE、カーネル一覧 |
| `Assets/Scripts/Solvers/Fft` | FFTの実行管理、Compute Shader、設定 |
| `Assets/Scripts/Solvers/Coupling` | APICとSWEの相互作用 |
| `Assets/Scripts/Solvers/LinearAlgebra` | PCG、Jacobi、行列演算 |
| `Assets/Scripts/Solvers/Shared` | Compute Shader間で共有する型・関数 |
| `Assets/Scripts/Math` | 状況設定に依存しない格子演算、ハッシュ、乱数、ノイズ |
| `Assets/Scripts/Rendering/Apic` | SSFR、粒子の描画密度、屈折、画面上の活動領域 |
| `Assets/Scripts/Rendering/SweFft` | SWE・FFTの水面描画、海面メッシュの生成と追従 |
| `Assets/Scripts/Rendering/Shared` | 共通の水中光学・照明・コースティクス、マテリアルの管理 |
| `Assets/Materials` | 水面と泡の外観設定 |
| `Assets/Scripts/Editor/Checks` | 明示的に実行する設定・GPU接続の回帰チェック |
| `Assets/Resources` | `Resources.Load`で読み込む計測・線形ソルバのCompute Shader |

Core直下で読む順番は、`SimulationManager` → `OceanSimulation` → `SimulationState`。
Unityのアセット参照はGUIDで結ばれるため、ファイルの移動時は`.meta`も一緒に移す。

描画を読むときは、`Rendering/Apic/ApicScreenSpace.shader`と
`Rendering/SweFft/SweFft.shader`の色の合成式から入る。
形状・背景・泡・照明の取得は、それぞれのフォルダ内のHLSLに置く。
`SweFftSurfaceData.hlsl`はSWE・FFTの合成に渡す値を取得し、共通の光学計算には`Shared`を使う。

### ハッシュ・乱数・ノイズ

`Math`の以下のファイルは、描画とCompute Shaderの両方からインクルードできる。
テクスチャ、マテリアル設定、時刻、ワールド座標系には依存しない。

| ファイル | 主な関数 |
| --- | --- |
| `Hash.hlsl` | `GridHash2D`、`PcgHash`、`SineHash` |
| `Random.hlsl` | `NextRandomFloat`、`GaussianFromUniform`、`NextGaussianPair` |
| `Noise.hlsl` | `GradientNoise2D`、`FractalRidgeNoise2D` |

乱数列の状態は呼び出し側のシードに持ち、`inout`で更新する。
フラクタルノイズに渡すサンプル幅は呼び出し側で計算する。0なら細部を省略しない。
泡の閾値・ノイズの倍率、FFTのシード生成、粒子の配置範囲は用途側で決める。
既存の数式・係数・乱数の更新順序を維持し、ノイズの切り出しによる見た目の変更を避ける。

## 実行の流れ

```mermaid
flowchart TD
    Manager[SimulationManager] --> Session[OceanSimulation]
    Manager --> Input[MouseWaterInteraction]
    Manager --> Debug[SimulationDebugControls]
    Settings[Settings または Profile] -->|コピー| Session
    Session --> SWE[SweSolver]
    Session --> APIC[ApicSolver]
    Session --> Coupling[FluidCoupling]
    Session --> Pressure[ApicPressureSolver]
    Pressure --> Linear[GpuLinearSolver]
    Session --> Terrain[TerrainCapture]
    Session --> Renderer[OceanSurfaceRenderer]
    Session --> Diagnostics[SimulationDiagnostics]
    Session --> State[SimulationState]
    State --> Buffers[SimulationBuffers]
    State --> Textures[SimulationTextures]
    Textures --> Factory[GpuTextureFactory]
    FFTManager --> FFT[FftOceanSimulation]
    FFT -->|IOceanWaveField| Session
    Renderer --> Grid[OceanGridGenerator]
```

| クラス | 責務 |
| --- | --- |
| `SimulationManager` | Inspectorの参照を組み立て、Unityの有効化・更新・無効化をセッションへ伝える |
| `OceanSimulation` | SWE・APIC・連成・圧力・描画・計測の実行順と寿命を管理する |
| `SimulationState` | セッション内で共有する設定・状態・GPUリソースを所有する |
| `SimulationBuffers` / `SimulationTextures` | バッファ・テクスチャを確保し、初期化失敗も含めて解放する |
| `GpuTextureFactory` | 物理モデルに依存しない、GPU読み書き用テクスチャの生成 |
| `SweSolver` / `ApicSolver` | 各ソルバのDispatchと固有のバインド |
| `FluidCoupling` | APIC→SWEの凝縮、SWE→APICの昇華 |
| `ApicPressureSolver` | 流体側の圧力問題を組み立て、線形ソルバへ渡す |
| `TerrainCapture` | Raycastによる地形取得、追従領域の移動、SWEの初期化 |
| `OceanSurfaceRenderer` | 実行用マテリアル、SSFRの登録、水面の表示切り替え |
| `SimulationDebugControls` | 入力とパネル描画。一時停止、表示の希望、マウス操作の占有を管理する |
| `SimulationDiagnostics` | フレーム時間・質量収支・発散・圧力残差のCSV記録 |

`SimulationState`はこのGPU実装の内部共有状態であり、汎用サービスとして公開しない。
ソルバは必要なリソースを借り、所有者以外から解放しない。

## 設定と状態

`Core/Settings/OceanSimulationSettings.cs`には、関連する設定グループをまとめて置く。
小さな設定クラスを一つずつ別フォルダへ散らさず、Inspectorと対応を追えるようにしている。

| 編集場所 | 内容 | 反映タイミング |
| --- | --- | --- |
| Settings → Domain | 領域、格子密度、粒子上限 | 再生開始／Restart |
| Settings → Pressure | PCG/Jacobi、反復回数、許容誤差 | 同上 |
| Settings → Coupling | 昇華・凝縮の係数 | 同上 |
| Settings → Interaction | マウスの半径・強さ | 同上 |
| Settings → Surface | SSFRの粒子半径・ブラー半径 | 同上 |
| Settings → Diagnostics | CSV記録の有効化・間隔・ウォームアップ | 同上 |
| FFTManager → Settings | FFTの解像度・スペクトル・カスケード | FFTの再生開始／Restart |
| マテリアル | 水・泡の色、反射、コースティクスなど | 再生開始／外観の反映ボタン |
| SimulationManagerの参照 | Compute Shader、追従対象、Camera、LayerMask、Ocean Grid | セッション生成時 |
| ゲームビューのデバッグ操作 | 一時停止、APICとSWE・FFTの表示 | 即時 |

Profileが指定されていればその設定を、未指定ならコンポーネントのSettingsを使う。
セッションは設定をディープコピーする。Profileにシーン内の参照やGPUリソースは保存しない。
サイズを変える設定を実行中の状態へ直接反映せず、Restartで再生成する。
Restartは水の状態を初期化する。外観の反映と表示切り替えでは状態を維持する。

## Unityの寿命とアセット参照

- `OnEnable`でセッションを生成し、`OnDisable`で解放する。
- `SimulationState`はSWE/APICのCompute Shaderの複製、バッファ、テクスチャを所有する。
- `TerrainCapture`は地形Texture2Dを所有し、`ApicPressureSolver`は線形ソルバと圧力行列を所有する。
- `SimulationDiagnostics`とSSFRの粒子数確認は、保留中のGPU読み戻しを完了してからリソースを解放する。
- `OceanSurfaceRenderer`がMaterialの実行用コピーを所有し、`OceanGridGenerator`はそれを借りる。
- 海面メッシュごとの差はMaterialPropertyBlockに置く。元のMaterialアセットを実行状態の置き場にしない。
- 初期化の途中で失敗した場合も、確保済みのリソースを解放する。
- 一時停止中も描画とデバッグ入力は処理し、計算と新規の粒子数読み戻しは進めない。
- デバッグ操作を無効化／コンポーネントを無効化したときは、その操作による一時停止を解除する。

FFTManagerは実行順-100、SimulationManagerは100。FFTを先に更新する。
計算クラスは`IOceanWaveField`を受け取り、FFTManagerそのものには依存しない。

### 旧設定の整理

MainSceneのSimulationManagerは新しいSettingsに移行済み。
`SimulationManager.Legacy.cs`と、シーンに残っていた旧フィールドを削除した。
現在のSettingsの値、コンポーネントのGUID、マテリアルやCompute Shaderへの参照は維持している。
新規コンポーネントは既定のSettingsを使う。旧形式しか持たない外部シーンの自動移行には対応しない。
FFTManager内の旧設定移行は、今回のCore整理とは別の機構として残している。

## 計測と確認

全体のCSV計測は`Diagnostics/SimulationDiagnostics.cs`と`Assets/Resources/REIMUDiagnostics.compute`に置く。
有効化はSettings → Diagnostics → Record。フレーム時間、質量の移動・損失、発散、圧力残差の各列を維持している。
SSFRの粒子数読み戻しは、粒子ゼロのとき描画を省くための実行処理なので残す。
線形ソルバの内部スカラーを外へ公開する未使用の診断用プロパティは削除した。PCG計算に必要なバッファ自体は残す。

回帰チェックは`Assets/Scripts/Editor/Checks`にまとめる。性能ベンチマークではない。
設定の確認はUnityメニューの **REIMU → Check C# Settings** から実行できる。

`SimulationChecks.RunBatch`は、設定コピー、小規模GPU計算、二つのセッション、追従、再有効化、繰り返し解放、
SWE・FFTの一括表示、CSV読み戻しを確認する。
**処理後にEditorを終了するため、隔離した検証用プロジェクトでのみ実行する。**
線形ソルバの既知解テストとAPIは[LINEAR_SOLVER.md](LINEAR_SOLVER.md)を参照。

### 今回の確認結果

- C#の実行用・Editor用コンパイル：エラー・警告ともに0件。
- 移動した12ファイルのGUID、MainSceneのSettings、シーン・アセット参照：維持。
- `SimulationChecks.RunBatch`：設定コピー、GPU生成・更新・解放、再有効化、SWE・FFT表示、CSV読み戻しが通過。
- 線形ソルバの既知解チェックは通過したが、続く圧力行列チェックで不一致がある。
  2×2×2の閉領域の対角成分は期待値3.01に対し6.01だった。計算側HLSLは今回変更しておらず、
  このアルゴリズムの確認はCoreの接続・寿命チェックから分離して残している。
- 本番シーンの見た目や性能は、この小規模チェックでは保証しない。

## 変更箇所を探すとき

- 計算の順番：`Core/OceanSimulation.cs`
- 初期化、所有リソース、共有状態：`Core/SimulationState.cs`、`Core/Gpu`
- 圧力問題：`Solvers/APIC/ApicPressureSolver.cs`
- PCG/Jacobi：`Solvers/LinearAlgebra`
- 砕波・昇華・凝縮：`Solvers/Coupling`、SWE/APICの対応カーネル
- 入力：`Input`、デバッグ入力：`Debugging`
- 地形と追従：`Environment/TerrainCapture.cs`
- 描画：`Rendering`、`ShaderFunctions`
- 計測の項目やCSV：`Diagnostics`

現在は3段FFT、基準海面y=0、地形の深度制限、CFL推定値などの前提がある。
各ソルバが任意の物理モデルやバックエンドへ自由に差し替えられる設計ではなく、APIC–SWE連成の内部構造として扱う。
