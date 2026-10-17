# REIMU の C# 設計

> 圧力解法の最新構成は [LINEAR_SOLVER.md](LINEAR_SOLVER.md) を参照。旧 `PcgPressureSolver` は `ApicPressureSolver`（流体側）と `GpuLinearSolver`（PCG/Jacobi共通API）に分離した。Pressure → Methodで切り替える。

## ファイル配置

| フォルダ | 置くもの |
| --- | --- |
| `Assets/Main/Core` | Unityコンポーネント、設定、セッション管理、計測 |
| `Assets/Main/Solvers/APIC` | APICの処理と圧力問題の組み立て |
| `Assets/Main/Solvers/SWE` | SWEの処理 |
| `Assets/Main/Solvers/FFT` | FFTのCompute Shaderと定数 |
| `Assets/Main/Solvers/Coupling` | APICとSWEの相互作用 |
| `Assets/Main/Solvers/LinearAlgebra` | 流体に依存しないPCG、Jacobi、行列演算 |
| `Assets/Main/Solvers/Shared` | 複数のCompute Shaderで使う型・関数 |
| `Assets/Main/Rendering/Voxelization` | APIC水面のボクセル化とMarching Cubes表 |
| `Assets/Main/Rendering` / `ShaderFunctions` / `Materials` | 描画処理、シェーダー関数、素材 |
| `Assets/Main/Environment` | FFTの実行管理と海面メッシュ |
| `Assets/Resources/LinearSolvers` | `Resources.Load`で読み込む線形ソルバの入口 |

Unityのアセット参照はGUIDを維持するため、移動時はファイルと`.meta`を必ず一緒に移す。

## Ocean の統合 Inspector

MainScene の SWESea と FFTSea は **Ocean** という1つの GameObject に統合した。
SimulationManager / FFTManager / OceanGridGenerator / FFTTracker は同じオブジェクト上で、それぞれの責務を維持する。再生時のLODメッシュ用の子オブジェクトは引き続き自動生成する。

Ocean の **SimulationManager Inspector** に以下をまとめた。ゲーム内CanvasなどのUIは不要。

- シミュレーション設定とProfile
- FFT設定（同じオブジェクトのFFTManagerを編集）
- 外観：SWE・FFT水面、APIC本体、飛沫のMaterialアセットをその場で編集
- 外観を実行中へ反映するボタンと、シミュレーション／FFTのRestartボタン

**計測の切り替え：シミュレーション設定 → Diagnostics → Record。** Profileを指定している場合はProfileの Settings → Diagnostics → Record が優先。再生開始、またはRestartで反映する。

外観の編集は元のMaterialアセットへ保存するので、再生終了後も残り、同じMaterialを使う他のオブジェクトにも影響する。**外観を実行中へ反映**は次の描画更新時に実行用コピーへ適用し、GPUバッファを再バインドする。水の状態は維持する。未設定のMaterialを新規に割り当てた場合はRestartする。

## 今回の範囲

C# の責務・設定・Unity オブジェクトの所有関係を整理した。Compute Shader の数式、PCG の反復方法、昇華・凝縮の順序は変更していない。高速化や物理精度の改善は次の段階で行う。

従来は `SimulationManager` の partial ファイルが一つのオブジェクトを構成し、入力・計算・描画・計測・メモリ管理を共有していた。今回は別インスタンスを持つクラスに分けた。ファイル数よりも「誰が呼び、誰が生成し、誰が解放するか」を分離の基準にした。

## クラスの関係

```mermaid
flowchart TD
    Manager[SimulationManager / Unityの入口] --> Session[OceanSimulation / 1セッションの所有者]
    Manager --> Input[MouseWaterInteraction]
    Profile[ローカル設定 または Profile] -->|コピー| Session
    Session --> SWE[SweSolver]
    Session --> APIC[ApicSolver]
    Session --> Coupling[FluidCoupling]
    Session --> Pressure[ApicPressureSolver]
    Pressure --> Linear[GpuLinearSolver]
    Session --> Terrain[TerrainCapture]
    Session --> Renderer[OceanSurfaceRenderer]
    Session --> Diagnostics[SimulationDiagnostics]
    Session --> State[SimulationState / SimulationBuffers]
    FFTManager[FFTManager / Unityの入口] --> FFT[FftOceanSimulation]
    FFT -->|IOceanWaveField| Session
    Renderer --> Grid[OceanGridGenerator]
```

| クラス | 責務 |
| --- | --- |
| `SimulationManager` | Inspector の参照を組み立てる。Unity の有効化・更新・無効化をセッションへ伝える |
| `OceanSimulation` | 初期化と解放、SWE/APIC/連成/圧力計算の実行順を管理する |
| `SweSolver` | SWE の転送適用、入力適用、サブステップ更新 |
| `ApicSolver` | 生存粒子リスト、移流、P2G、発散、G2P |
| `FluidCoupling` | APIC→SWE の凝縮、SWE→APIC の昇華 |
| `ApicPressureSolver` | APICから圧力問題を組み立て、解法に渡す |
| `GpuLinearSolver` | GPU上でPCGまたはJacobiを実行する |
| `TerrainCapture` | Raycast による地形取得、水平方向の領域移動、SWE の初期化 |
| `OceanSurfaceRenderer` | ボクセル化・Marching Cubes・飛沫描画・水面マテリアルへのバインド |
| `SimulationDiagnostics` | 計測バッファ、非同期読み戻し、CSV。計測項目の意味は従来通り |
| `MouseWaterInteraction` | カメラとマウスを `WaterInteraction` に変換する |
| `FftOceanSimulation` | FFT テクスチャの生成と時間更新。シーンや描画マテリアルを操作しない |
| `OceanGridGenerator` | LOD の Mesh と子オブジェクトを所有する |

`SimulationState` は、この GPU バックエンド内だけで共有する状態。グローバル変数やサービス検索の代わりに、コンストラクターで各処理へ渡す。ソルバがバッファを借りて使い、所有者以外から勝手に解放しない。

これは現在の APIC–SWE 連成に特化した内部構造であり、各ソルバ単体が任意のバックエンドに差し替え可能になったという意味ではない。公開 API では `OceanSimulation` と入力データ、FFT の出力契約を境界にしている。

## 設定値の置き場所

| 種類 | 編集場所 | 実行中の扱い |
| --- | --- | --- |
| 領域、格子密度、粒子上限 | Settings → Domain | セッション開始時にコピー |
| PCG 反復回数 | Settings → Pressure | 同上 |
| 昇華・凝縮の係数 | Settings → Coupling | 同上 |
| マウスの半径・強さ | Settings → Interaction | 同上 |
| 粒子の表面半径、等値面閾値、ボクセル密度、飛沫判定 | Settings → Surface | 同上 |
| CSV の有効化・間隔・ウォームアップ | Settings → Diagnostics | 同上 |
| FFT の解像度・スペクトル・カスケード | FFTManager → Settings | FFT 開始時に配列を含めてコピー |
| 水の色、泡の色、反射などの見た目 | 既存の Material アセット | 描画用にコピーを作成 |
| Compute Shader、追従対象、Camera、地形 LayerMask、Ocean Grid | SimulationManager の参照 | シーン依存の配線 |
| 粒子バッファ、SWE 状態、FFT テクスチャなど | 実行用クラス内部 | Inspector には保存しない |

### 共通プリセット

Project の Create → REIMU → Simulation Profile から作成し、SimulationManager の Profile に割り当てる。同じ設定を複数シーンで使いたいときに利用する。

- Profile が空なら、そのコンポーネントの Settings を使う。
- Profile があれば、その Profile を優先する。ローカル Settings は使わない。
- Profile は数値設定だけを保存する。シーン内の Transform や GPU バッファを入れない。
- 現在のシーンは Profile 未設定のまま。既存の値をローカル Settings に移行する。

### 再生中の変更

今回の設計では、数値設定と元の Material を変更しても、実行中のコピーには即反映しない。サイズ変更でバッファと設定が不一致になることを防ぐため、反映のタイミングを明示した。

- SimulationManager のコンポーネントメニュー → **Restart Simulation (apply settings)** で再生成する。
- FFTManager は **Restart FFT (apply settings)** を使う。
- Restart はシミュレーション状態を初期化する。再生の停止・再開でも反映される。
- OceanGridGenerator の resolution / baseSize は、再生前に変更する。

将来、連成係数や色だけをリアルタイム調整したければ、サイズを決める設定と調整可能な設定を分けて、検証済みの値を適用する専用 API を追加する。公開フィールドを直接読んで毎フレーム構成が変わる方式には戻さない。

## Unity の寿命管理

### セッション単位の所有

`OnEnable` で生成し、`OnDisable` で解放する。従来の「Start で一度だけ生成、OnDisable で解放」では、再有効化すると解放済みバッファを使ってしまう。今回はセッションごと作り直す。

- `SimulationState` が SWE/APIC/ボクセル用 ComputeShader の複製と `SimulationBuffers` を所有する。
- `SimulationBuffers` は各バッファを明示的に解放して null に戻す。Reflection による探索や Release と Dispose の二重呼び出しをしない。
- `TerrainCapture` が地形 Texture2D を所有する。
- `SimulationDiagnostics` は GPU 読み戻しの完了を待ってから、自分のバッファを解放する。
- `OceanSurfaceRenderer` が描画用 Material のコピーを所有する。
- `OceanGridGenerator` はその Material を借りる。`.material` による暗黙の複製を避け、`sharedMaterial` に実行用コピーを渡す。MeshSize 等は従来通り MaterialPropertyBlock を使う。
- `FftOceanSimulation` は RenderTexture を Release した後、Unity オブジェクトも Destroy する。
- 初期化の途中で例外が発生した場合も、そこまでに確保したリソースを解放する。

### 共有アセットへの書き込みを避ける理由

同じ ComputeShader アセットのバッファやパラメータを複数インスタンスが上書きすると、後から書いた値が別のシミュレーションへ混入する。Material も同様。実行用コピーを所有者ごとに用意し、シーンのアセットを状態置き場にしない。

FFTManager と SimulationManager が同じ水面 Material をそれぞれ更新していた処理も整理した。FFT は波データを出力し、描画クラスがそのデータを受け取って Material に設定する。

FFTManager は実行順 -100、SimulationManager は 100。FFT を先に更新する。計算クラスは `IOceanWaveField` を受け取るので、MonoBehaviour そのものに依存しない。

## 保存データとの互換性

- 既存の MonoBehaviour の script GUID は維持している。
- 旧設定フィールドを非表示で保持し、バージョン番号が 0 のときだけ新しい Settings に移す。
- 新しい Settings の編集後、古い値で毎回上書きしない。
- この移行コードは `SimulationManager.Legacy.cs` と FFTManager 内に限定している。
- MainScene の Ocean Grid 参照は設定済み。手動の再アタッチは不要。
- 他のシーンや Prefab を持っている場合は、その SimulationManager に対応する Ocean Grid を割り当てる。

## C# 側で修正した接続上の問題

1. 地形を Shader のグローバル状態へ設定する方式を廃止した。その過程で、APIC の Advect / Condense に渡す名前が `_TerrainHeightMap` となっていた誤りと、MarchingCubes への渡し忘れを修正した。実際の名前は `TerrainHeightMap`。
2. APIC のグリッドは Compute 上で x,z,y 順なので、Dispatch 数もその順にした。立方体領域の既定設定では値は従来通り。
3. カメラ未設定、入力デバイスなし、dt = 0、初期化失敗に対応した。
4. カーネル名が存在しないときは初期化を失敗させる。無関係な kernel 0 を呼び続けない。
5. 描画用 Bounds の中心を追従領域に合わせた。範囲の大きさ自体は従来の保守的な値を維持している。

## 検証

Unity 6000.3.6f1 の隔離プロジェクトで、小さな格子を使って以下を実行した。性能ベンチマークではなく、設計変更で壊れやすい接続と寿命の確認。

- 旧設定からの移行、再移行による上書き防止、設定コピーの独立性
- 不正な格子設定の拒否
- 同じシェーダーアセットから 2 セッションを生成し、交互に更新
- 8×8×16 の領域での Dispatch、追従移動
- 多重 Dispose、解放後の再生成
- CSV の GPU 読み戻しを残した状態での終了
- SimulationManager の無効化・再有効化
- 水面 Material が元アセットと別のインスタンスであること、解放時に描画が停止すること

再現用コードは `Assets/Main/Editor/RefactorChecks.cs`。設定移行だけなら Unity メニューの REIMU → Check C# Settings Migration から実行できる。RunBatch は検証後に Editor を終了するため、普段作業している Editor では呼ばない。

MainScene の水面・泡・反射・飛沫の目視確認は未実施。小規模 GPU テストが通っても、フルサイズの描画品質やフレーム時間を保証するものではない。

## 次に Compute を改善するとき

- 圧力解法を変更する：`PcgPressureSolver` と対応する Compute の境界から着手する。
- 砕波・質量変換を変更する：`FluidCoupling` と SWE/APIC の Sublimate / Condense を見る。
- 活動領域を限定する：`ApicSolver` のリスト構築と `SimulationBuffers` の構成を見直す。
- 描画負荷を減らす：`OceanSurfaceRenderer` のボクセル化と描画を変更する。
- APIC/FLIP 比較：P2G/G2P の契約を先に整理する。今回は APIC のまま。

現段階では、3 段 FFT、基準海面 y=0、地形の深度制限、CFL 推定値、各カーネルの thread group サイズなど、従来の Compute に由来する前提が残る。「任意の流体に使える汎用ライブラリが完成した」とは説明しない。

## 就活で説明するときの要点

「クラスを増やした」ではなく、次の判断を説明できることが重要。

1. **責務**：数式の変更、入力方法の変更、描画方法の変更が、それぞれ別のクラスに収まるようにした。
2. **所有**：GPU リソースは一つのセッションが所有し、初期化失敗と無効化を含めて解放経路を決めた。
3. **設定と状態の区別**：再利用する数値は Profile、シーン依存の参照は MonoBehaviour、実行中の状態は通常の C# オブジェクトに置いた。
4. **Unity の理解**：OnEnable/OnDisable、アセット共有、Material の複製、RenderTexture の Release/Destroy、シリアライズ移行を明示的に扱った。
5. **抽象化の範囲**：FFT の出力には小さなインターフェースを置き、まだ実装のない解法のために巨大な汎用インターフェースは作らなかった。
6. **検証の境界**：接続・寿命のテストと、物理精度・性能・見た目の検証を区別した。
