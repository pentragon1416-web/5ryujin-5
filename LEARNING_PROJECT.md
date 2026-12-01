# 5ryujin-5の学習用途

このプロジェクトは、プレイヤー対CPUの学習専用です。

- 対局終了時に、人間が選んだ手を`TrainingArtifacts/Human/`へ保存します。
- CPU対CPUの自己対戦データは学習へ混ぜません。
- Unityの`Tools > 五竜陣 > プレイヤー対CPUデータを学習...`から学習します。
- 学習モデルは`Assets/Resources/AI/human_policy_model.json`へ保存され、HARD CPUが読み込みます。
- CPU対CPUの自己対戦学習は、別プロジェクト`5ryujin-4`で行います。
- `5ryujin-4`の採用モデルを`Assets/Resources/AI/policy_value_model.json`へ反映すると、NORMAL CPUが読み込みます。
- NORMAL・HARDとも、対応するモデルを読み込めない場合は従来のMCTSで対戦します。

ゲームルールを変更した場合は、両プロジェクトの`GameCore`に同じ変更を反映してください。
