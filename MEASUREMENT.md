# REIMUの基準計測

`MainScene`では `SimulationManager` の **Baseline Recording** が有効です。再生すると最初の3秒を除き、約1秒ごとにCSVを記録します。追加のアタッチは必要ありません。保存先の絶対パスは再生開始時にUnityのConsoleへ表示されます。ビルドでも `Application.persistentDataPath/REIMU/` に保存します。

同じカメラ位置・解像度で、静止状態と激しく操作した状態をそれぞれ20秒程度記録してください。プレイを止めるとCSVが閉じられます。計測を止めるときは **Baseline Recording** をオフにします。

主な列:

| 列 | 意味 |
| --- | --- |
| `frame_mean_ms`, `frame_p95_ms`, `frame_max_ms` | 記録区間の実フレーム時間。CPU・GPUの内訳ではありません。 |
| `simulation_rate` | 進んだシミュレーション時間 ÷ 現実時間。1なら実時間に追従。 |
| `swe_volume_m3`, `particle_volume_m3` | SWEの水深積分と、生存APIC粒子の質量の合計。コード上、粒子質量は水の体積として扱われます。 |
| `volume_change_m3` | 前回記録との差。追従グリッドが動いた区間では空欄です。 |
| `live_particles`, `occupied_apic_cells` | 生存粒子数と、内部に質量を持つ3Dグリッドセル数。 |
| `raw_grid_div_abs_mean_per_s` | 圧力投影前の3D速度場の発散絶対値平均。 |
| `pressure_rhs_abs_mean`, `rhs_nonzero_cells` | 既存の圧力計算へ渡した右辺の大きさと、非ゼロのセル数。右辺は発散とは単位が異なります。 |
| `projected_grid_div_abs_mean_per_s` | G2Pで使う圧力補正をグリッド上に再現した速度場の発散絶対値平均。`raw_grid_div_abs_mean_per_s` と同じセル集合で比較します。粒子速度から再構築した次フレームの発散ではありません。 |
| `pressure_residual_abs_mean`, `pressure_residual_to_rhs_ratio` | PCG反復終了時の残差の絶対値平均と、右辺絶対値合計に対する残差絶対値合計の比。比が小さいほど線形方程式がよく解けています。 |
| `swe_solver_delta_m3` | SWE更新のフラックス計算による体積変化。領域境界を通る流出入や離散化誤差も含みます。正負付きです。 |
| `swe_sponge_delta_m3`, `swe_clamp_delta_m3` | SWE境界のスポンジ処理と、負の水深をゼロにする処理による体積変化。正負付きです。 |
| `particle_outflow_loss_m3` | APIC領域の外へ出て消去された粒子の質量。正値です。 |
| `condensed_particle_m3`, `condensation_swe_gain_m3` | 凝縮で消えた粒子質量と、固定小数点の加算を経てSWEに実際に反映した体積。差は凝縮時の損失または増加です。 |
| `sublimated_swe_loss_m3` | 昇華でSWEから差し引いた体積。コード上は同量の粒子生成を意図しています。 |
| `accounted_volume_change_m3`, `unexplained_volume_change_m3` | 上記のSWE更新・粒子消去・凝縮で説明できる総体積変化と、観測した総体積変化との差。追従グリッドが動いた区間では後者は空欄です。 |
| `grid_shifted` | 記録区間に追従グリッドが移動した場合は1。 |

`volume_change_m3` はSWE境界のスポンジ処理、粒子の領域外消去、数値誤差も含みます。移動しないカメラでの傾向を比べるための値であり、厳密な保存則の検証値ではありません。CSVの集計はGPUで行い、約1秒ごとに小さな集計バッファだけを非同期で読み戻します。追加のイベント蓄積と圧力補正後の再構築には、デフォルト設定で約12 MBのGPUメモリと追加の計算が必要です。純粋な性能測定では **Baseline Recording** をオフにしてRenderDocやUnity Profilerでも比較してください。

追加の体積変化列は前回のCSV記録から今回の記録までに起きた処理を合計します。最初の記録と `grid_shifted=1` の区間では総体積との照合をしません。昇華はSWEから粒子へ同量を移す想定なので、`accounted_volume_change_m3` には相殺される項として含めていません。`unexplained_volume_change_m3` が大きい場合は、粒子生成先の上書きや、ここで数えていない処理を調べます。
