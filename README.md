# CoupledFluid

Unity 6000.3.6f1 / URPで作成した、APIC・SWE・FFTの連成流体シミュレーションです。
実行シーンは `Assets/Scenes/MainScene.unity` です。

## フォルダ構成

```text
Assets/
├─ Scenes/                  実行シーン
├─ Materials/               水面・APIC・海底のマテリアル
├─ Textures/                空・コースティクス・地形データ
├─ Settings/                URP設定とCompute Shaderの参照
└─ Scripts/
   ├─ Core/                 実行管理、設定、GPUリソースの生成・解放
   ├─ Solvers/
   │  ├─ Apic/              APICと圧力問題の組み立て
   │  ├─ Swe/               浅水方程式、泡、時間刻み、領域追従
   │  ├─ Fft/               FFT海面の生成
   │  ├─ Coupling/          SWEとAPICの体積・運動量の移送
   │  ├─ LinearAlgebra/     PCG、行列積、内積
   │  └─ Shared/            ソルバ共通の型・定数・活動格子の処理
   ├─ Rendering/
   │  ├─ Apic/              粒子のSSFR描画
   │  ├─ SweFft/            SWE・FFT水面と海面メッシュ
   │  └─ Shared/            共通の光学・照明・コースティクス
   ├─ Math/                 格子演算、補間、乱数、ノイズ
   ├─ Environment/          地形の取得
   ├─ Input/                水面への操作入力
   ├─ Player/               プレイヤーとカメラの操作
   ├─ Debugging/            再生中の表示切り替え・一時停止
   ├─ Diagnostics/          計測とCSV・ZIPの書き出し
   └─ Editor/               インスペクタと回帰チェック

Packages/                   パッケージの依存関係
ProjectSettings/            Unityプロジェクトの設定
```
