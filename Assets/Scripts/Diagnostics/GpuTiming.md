# ビルド内での処理別GPU計測

Build Profilesの **Development Build** を有効にしてビルドする。Autoconnect ProfilerやDeep Profilingは不要。
実行時のCtrl+R、Ctrl+O、画面表示、CSV・JSON・ZIPの保存先は従来どおり。
計測用の設定はシーンへ追加しなくてよい。

通常ビルドやGPU Recorder非対応の環境でも、従来のフレーム時間・粒子数の記録は使える。
処理別GPU時間は取得不可として空欄になり、JSONの `gpuBreakdownStatus` に理由を残す。
対応環境ではこの値が `available` になる。ただし実際に時間が返ったかはCSVの `gpu_stage_frames` でも確認する。
非表示で実行するとGPU時間が返らない環境があるため、計測中はゲーム画面を表示しておく。

## CSVの追加項目

通常の集計CSVの末尾へ追加する。`.frames.csv` の形式は変更しない。
各処理に `gpu_<名前>_mean_ms` と `gpu_<名前>_samples` の2列がある。

| 名前 | 計測範囲 |
| --- | --- |
| fft | 全カスケードのスペクトル更新・IFFT |
| swe | 全サブステップ、泡更新、次回用の波速測定 |
| apic_clear | 格子・圧力行列・残差のクリア |
| apic_advect | 粒子移流、活動粒子一覧、間接引数 |
| apic_p2g | P2G、活動タイル一覧、速度正規化、発散 |
| apic_pressure | 圧力行列の構築、PCGまたはJacobi、速度修正 |
| apic_g2p | 速度・アフィン行列の粒子への転写 |
| coupling | 移送量クリア、凝縮、SWEへの移送と入力反映、昇華 |
| surface_density | SSFR用の密集度準備 |
| ssfr_classify | カメラごとの可視粒子分類 |
| ssfr_particles | 水粒子の前面深度、厚さ、裏面深度 |
| ssfr_tiles | 水・泡の活動画面タイル抽出 |
| ssfr_filter | 水塊の平滑化2パス |
| ssfr_composite | 水塊の光学計算と背景合成 |
| ssfr_foam | 泡密度描画と泡合成 |
| transparents | SWE・FFTを含む通常の透明描画全体 |
| diagnostics | 計測自身のGPU集計 |

従来の大分類を保ったまま、次の内訳を追加した。JSONの `gpuStages[].parent` に親の列名を記録する。

| 名前 | 親 | 計測範囲・主な仕事量 |
| --- | --- | --- |
| apic_active_list | apic_advect | 全粒子スロット走査・活動一覧・間接引数。粒子容量に依存 |
| apic_particle_advect | apic_advect | 一覧の粒子移流・衝突。dispatch_particlesに対応 |
| apic_scatter | apic_p2g | P2Gのみ。格子へ転写するのはgrid_particles、一覧の他の要素は早期終了 |
| apic_tile_build | apic_p2g | 全タイルの印を走査・活動一覧・間接引数。確保したタイル数にも依存 |
| apic_grid_velocity | apic_p2g | 速度正規化・発散。active_tilesに対応 |
| apic_pressure_build | apic_pressure | 圧力セル分類・行列構築。active_tilesに対応 |
| apic_pressure_iterate | apic_pressure | PCG/Jacobiの初期化・反復・最終残差。active_tilesと反復設定に依存 |
| apic_pressure_project | apic_pressure | 圧力勾配による格子速度修正。active_tilesに対応 |

**親と内訳を重複して加算しない。** 内訳同士は重ならないが、親には区間境界などの費用も含まれる。
反復区間はループ本体だけの時間ではない。GPU上で収束した後も一部の命令発行・処理は続くので、
設定した反復数だけを使って厳密に比例換算できるわけではない。

`gpu_stage_frames` は何らかの処理区間のGPU結果を取得できた観測フレーム数。
各 `mean_ms` の分母は共通で、このフレーム数を用いる。実行されなかった区間は0msとする。
各 `samples` は、その区間のサンプルが返ったフレーム数。Dispatch回数ではない。
同じフレームで複数回実行された区間は合算する。複数のゲームカメラがあればその描画時間も合算する。
全区間の結果が未取得なら平均値を空欄とし、0msとは区別する。

全期間の処理別平均を求める場合は、各行の `mean_ms` を `gpu_stage_frames` で重み付けする。
区間の実行頻度も含めた平均なので、個別の `samples` を平均の分母に用いない。

## 区間内の仕事量

集計CSVの末尾に `workload_frames` と、以下の各指標の
`workload_<名前>_mean`・`workload_<名前>_max` を追加した（JSONのschemaVersionは6）。
従来の `live_particles`、`apic_grid_particles`、`active_apic_tiles` などは区間末尾の状態として残す。

| 名前 | 採取する時点と対象 |
| --- | --- |
| dispatch_particles | 移流前に作る生存粒子一覧の件数。移流・P2G・G2Pへ渡す一覧の長さ |
| grid_particles | P2G直前、その一覧内で生存し、格子内にいる粒子。実際に転写する件数 |
| ballistic_particles | P2G直前、その一覧内で生存し、格子外にいる粒子 |
| active_tiles | P2G後の活動タイル数。速度・圧力計算の対象 |
| clear_tiles | クリアに使った前回の活動タイル数。初回の全域クリアでは全タイル数 |

一覧を作った後に凝縮して消えた粒子は `grid_particles`・`ballistic_particles` に含めない。
そのフレームに昇華した粒子は次フレームから一覧に入るため、区間末尾の生存粒子数とも異なる。
このため `dispatch_particles = grid_particles + ballistic_particles` とは限らない。

平均の分母は `workload_frames` で、`window_frames` と同じフレームを含む。
一時停止中のフレームはシミュレーションの仕事量を全項目0として数える。
全期間の平均は `workload_frames` で重み付けし、最大値は各行の最大値の最大を取る。
GPU時間の取得フレーム数 `gpu_stage_frames` とは別の分母なので混同しない。

計測中・ウォームアップ後だけ活動粒子一覧を読み、グループ内で件数をまとめる。
粒子ごとの共有カウンタへのアトミック加算や毎フレームのCPU読み戻しは行わない。
合計は上位・下位32bitで保持し、区間ごとに既存の読み戻しへまとめる。
集計自身の負荷は `gpu_diagnostics_mean_ms` に含まれる。計測停止中はこれらをDispatchしない。

## 結果の解釈

- GPU Recorderは結果が3フレーム遅れて届く。返却時の集計区間へ記録するため、同じ行の粒子数との厳密なフレーム対応はない。
- 計測開始・ウォームアップ直後の4フレーム、および停止時点で未返却の末尾は処理別集計に含めない。取得のために毎フレームGPUを待たせない。
- `transparents` は水だけを分離した時間ではなく、URPが描く通常の透明オブジェクト全体。SSFRは別区間なので含まない。
- 内訳と親を除いた大分類同士は重複しない。不透明描画、シャドウ、ポスト処理など範囲外の処理もあるため、処理別合計を全体GPU時間と同一視しない。全体GPU時間は取得元と集計対象フレームも異なる。
- Development BuildとGPU区間の計測には追加負荷がある。通常ビルドの性能表と、計測用ビルドの内訳は区別して示す。
- 同時に複数の海を記録する構成には対応しない。2つ目の記録では処理別時間を空欄にし、JSONへ理由を残す。

計測区間の定義と取得条件はZIP内のJSONにも記録する。
これらは元の連成シーンでの実測であり、フルAPICの推定を直接測定した値にはしない。
