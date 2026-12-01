# 五竜陣AI強化開発 第3-B-2段階 実装・検証報告書

- 作成日: 2026年11月25日
- 対象: `C:\Users\pentr\5ryujin-5`
- Unity: 2022.3.62f3

## 1. 結論

オープニングスイート評価機能の実装と検証を完了した。既存コードは変更せず、Editor限定の新規assemblyとテストassemblyだけを追加した。

- モデルを使わない固定序盤局面: 24種類
- 手数: 8～13手、各4局面
- 再開手番: Player 1・Player 2各12局面
- スイートSHA-256: `C8FAD8DD46D0A6F5E3F0E4C06443E4AA0EF366D21C89504CF50793423E48DE26`
- Unityコンパイル: エラー0件
- EditModeテスト: 157/157件合格（既存149件＋新規8件）
- 同条件再生成: 完全一致
- 少数局動作確認: 2局面4局、全局正常終了
- 違法手・探索失敗・異常終了: 0件
- 保護対象: 作業前後のSHA-256が全て一致

48局の本評価、第51回学習、WebGL Build、公開は実施していない。

## 2. 実装内容

### 2.1 固定局面の生成

正式ルールの`GameRules.GetLegalMoves`と固定乱数`DeterministicRandom`だけを使い、初期状態から合法手を再生して候補局面を生成する。新旧モデル、Hardモデル、MCTSは局面生成に使用しない。

生成条件は次のとおり固定した。

- スイートID: `normal-opening-suite-v1-20261125`
- 生成器版: `model-independent-stratified-v1`
- ルール版: `goryujin-rules-v1`
- 乱数版: `xorshift64star-v1`
- マスターシード: `2026112501`
- 各手数の候補数: 40
- 候補総数: 240
- 採用数: 24

各手ではPassと`td`を除いた合法手を駒種別に分け、駒種を抽選してから、その駒種内の配置を抽選する。合法手の並び順も駒種、orientation、y、xで固定した。

### 2.2 局面の保存と復元

局面の正本は盤面配列ではなく合法手列である。復元時は`new GameState()`から各手を`GameRules.TryApplyMove`で適用する。

これにより次が正式ルールの処理によって一体として復元される。

- 盤面と各セルの陣営・竜ID
- 現在手番
- 使用済み駒と残存駒
- 開始P
- マグネットと接続中の竜
- 次に使用する竜ID
- 到達値、連続Pass、手数、勝敗状態

盤面全セル、残存駒、マグネット、手番、手数などから局面SHA-256を作り、再生後に照合する。さらに再生後の合法手集合SHA-256もテストで一致を確認した。

### 2.3 対称重複検査

正式ルール上で等価と確認できる左右反転だけを使用した。既存の`PolicyValueFeatureEncoder.MirrorMoveHorizontally`で全手を反転し、反転後の手列を正式ルールで再生できることを確認する。

元局面と左右反転局面のSHA-256の小さい方を正規化値として採用し、24局面間で重複しないことを検査した。上下反転や陣営交換は、先手順序まで含めた正式な等価性を保証できないため重複判定には使用していない。

### 2.4 陣営交換評価

各局面から次の2局を作る。

1. 新モデルがPlayer 1、旧モデルがPlayer 2
2. 旧モデルがPlayer 1、新モデルがPlayer 2

2局は同じ局面SHA-256と同じ対局シードを使い、モデルの担当陣営だけを交換する。対局開始前に局面を毎回合法手列から再生する。

### 2.5 実運用探索条件

評価エージェントは次の条件で生成する。

| 項目 | 値 |
|---|---:|
| 探索回数 | 64 |
| ロールアウト深さ | 0 |
| 候補手数 | 12 |
| 到達度評価 | 有効 |
| 干渉評価 | 有効 |
| 任意Pass | 有効 |
| ルート訪問回数サンプリング | 0 |

モデルIDとSHA-256を開始前に検査し、読込失敗時は中止する。フォールバックは実装していない。

### 2.6 組単位集計

同じ局面の2局を1組として、勝ち1点、引き分け0.5点、負け0点の`pairScore`を計算する。保存内容は次のとおりである。

- 全体及び陣営別の勝敗
- 新2勝、1勝1敗、旧2勝の組数
- 組平均得点
- 組単位Bootstrap 95%区間
- 組内の新旧ラベルを交換する正確な片側無作為化検定
- 引き分け、異常終了、違法手、探索失敗

### 2.7 中断・再実行の安全性

- 出力先が空でなければ対局開始前に拒否する。
- 開始時に`RUNNING.txt`を作る。
- 例外時は`FAILURE.txt`を保存する。
- 棋譜JSONLは一時ファイルへ書いた後に確定名へ移動する。
- 全出力と保護ハッシュ照合後だけ`EVALUATION_COMPLETE.txt`を作る。
- 再実行コマンドは元の出力先ではなく`_rerun`付きの新規出力先を使用する。
- 変更されたスイートは固定SHA-256検査で拒否する。

実際に既存の動作確認出力先を指定して再実行し、次のエラーで対局開始前に拒否されることを確認した。

`IOException: 出力先が空ではありません。上書きしません`

## 3. 新規追加ファイル

### 3.1 Editor専用実装

- `Assets/Editor/AI/OpeningSuite/Goryujin.AI.OpeningSuite.Editor.asmdef`
- `Assets/Editor/AI/OpeningSuite/OpeningSuiteModels.cs`
- `Assets/Editor/AI/OpeningSuite/OpeningSuiteGenerator.cs`
- `Assets/Editor/AI/OpeningSuite/OpeningSuiteStateReplayer.cs`
- `Assets/Editor/AI/OpeningSuite/OpeningSuiteMatchRunner.cs`
- `Assets/Editor/AI/OpeningSuite/OpeningSuiteStatistics.cs`
- `Assets/Editor/AI/OpeningSuite/NormalModelOpeningSuiteEvaluation.cs`

### 3.2 追加テスト

- `Assets/Tests/EditMode/OpeningSuite/Goryujin.AI.OpeningSuite.Editor.Tests.asmdef`
- `Assets/Tests/EditMode/OpeningSuite/OpeningSuiteTests.cs`

Unityが上記各ファイルの`.meta`を自動生成した。新規assemblyは`Editor`限定であり、ゲーム本体やPlayer Buildには含まれない。

### 3.3 固定スイート生成物

- `TrainingArtifacts/NormalModelOpeningSuite/suite_v1/opening_suite.json`
- `TrainingArtifacts/NormalModelOpeningSuite/suite_v1/opening_suite.sha256`
- `TrainingArtifacts/NormalModelOpeningSuite/suite_v1/generation_manifest.txt`
- `TrainingArtifacts/NormalModelOpeningSuite/suite_v1/candidate_audit.csv`

### 3.4 動作確認記録

- `TrainingArtifacts/NormalModelOpeningSuite/smoke_20261125_stage3b2/`
- `TrainingArtifacts/NormalModelOpeningSuite/smoke_20261125_stage3b2_unity.log`
- `TrainingArtifacts/NormalModelOpeningSuite/editmode_results_final2.xml`
- `TrainingArtifacts/NormalModelOpeningSuite/editmode_tests_final2.log`
- `TrainingArtifacts/NormalModelOpeningSuite/validate_suite.log`
- `TrainingArtifacts/NormalModelOpeningSuite/rerun_safety.log`

## 4. 局面の生成・選定条件

候補局面は次を満たす場合だけ選定対象とした。

- 全手が正式ルールで合法
- Passと`td`を含まない
- 再生中及び再生後に勝敗未確定
- 両陣営に通常の合法配置が1手以上ある
- 両陣営に次の1手で勝つTouchdownがない
- 前進度差が6以下
- 通常合法手数の多い側と少ない側の比が6以下
- マグネット数の差が6以下
- 完全重複及び左右鏡像重複がない

240候補の結果は次のとおりだった。

| 区分 | 件数 |
|---|---:|
| 品質条件合格・非採用 | 177 |
| 前進度差が大きいため除外 | 39 |
| 最終採用 | 24 |

品質条件を満たす候補をバランス指標順に並べ、最初の1件を選んだ後、手列の駒種、orientation、x、yの差が大きい候補を順に追加した。各手数4局面を採用し、採用後にスイートSHA-256をコードへ固定した。

局面選定に新旧モデルのPolicy、Value、勝敗は使用していない。少数局動作確認後も局面は変更していない。

## 5. 固定序盤24局面

深さ欄と合法手欄は`Player 1 / Player 2`の順である。

| 局面ID | 手数 | 再開手番 | 生成シード | 対局シード | 深さ | 通常合法手数 | 局面SHA-256 |
|---|---:|---|---:|---:|---:|---:|---|
| opening-01-ply-8 | 8 | Player 1 | 2026239286 | 2030000001 | 6/6 | 326/347 | `367A23864575022368750AA7ACD242C9EEA418663F57A271A7D8CEC61E80236F` |
| opening-02-ply-8 | 8 | Player 1 | 2026247205 | 2030000002 | 8/9 | 381/319 | `982E23440CD8923C1EC4A1415BE5B4853707087FF9C21978EED88ADD218E7BBB` |
| opening-03-ply-8 | 8 | Player 1 | 2026334314 | 2030000003 | 7/13 | 318/365 | `C0E1BCC92FC2ED9AA81A02E48C5C133ACA1E0DE4C8D77869A11A4B2CCEA666D8` |
| opening-04-ply-8 | 8 | Player 1 | 2026421423 | 2030000004 | 2/2 | 244/310 | `20E1ABDBAD494802BE95FF118A90F7F4BBCECB132C7207BED51F666E75A382F8` |
| opening-05-ply-9 | 9 | Player 2 | 2026145258 | 2030000005 | 6/6 | 309/298 | `8A2D18DBAAC46FA87DCC4662A1BA0CF2FCF09C9DD95248B01160EFA902BBCA7C` |
| opening-06-ply-9 | 9 | Player 2 | 2026184853 | 2030000006 | 11/7 | 349/348 | `308D8A7737B7FB908A9413ECBBD55863153CD4E39D75BE0C2942BC0B55F5C539` |
| opening-07-ply-9 | 9 | Player 2 | 2026319476 | 2030000007 | 4/6 | 264/301 | `F84DB838B4297721795C2AF3EDABB55D8B3642FC4A20F14A762B15573FBCAFC2` |
| opening-08-ply-9 | 9 | Player 2 | 2026366990 | 2030000008 | 8/9 | 372/316 | `8952798CD49EFC103DCCE760BBC9BCF8C899E8A7C0574F26774F2C82D2C4EE7D` |
| opening-09-ply-10 | 10 | Player 1 | 2026265043 | 2030000009 | 6/2 | 365/246 | `199E1F4C86FAA34698F8F358056EB6D784B89D77242C5CC98A5340D0EFDD2B3E` |
| opening-10-ply-10 | 10 | Player 1 | 2026288800 | 2030000010 | 4/6 | 272/296 | `C1776AF9F1C22026ED3EF463E2159653E0418462300DC6CF484E460CA8CA8965` |
| opening-11-ply-10 | 10 | Player 1 | 2026375909 | 2030000011 | 9/9 | 349/326 | `E18EC8C15CFDF73E2C921AE30E15C6E0AA6534AE76C5737A011B0DE33BE5E641` |
| opening-12-ply-10 | 10 | Player 1 | 2026383828 | 2030000012 | 8/11 | 297/355 | `952CC1B93F89024EAF79E6EC4302D1E126AEC0A6B8BD071316C01449D8422DAF` |
| opening-13-ply-11 | 11 | Player 2 | 2026266043 | 2030000013 | 10/9 | 320/322 | `B658A15F7EEF1EC300F1201114995DF9008483689A6C9F5B4BADEA205E27787A` |
| opening-14-ply-11 | 11 | Player 2 | 2026345233 | 2030000014 | 5/5 | 278/299 | `B20D3A79585A8F4E8D4E6FF8D610CCC1FED5995BFE4E762E15DDACCFA141132C` |
| opening-15-ply-11 | 11 | Player 2 | 2026424423 | 2030000015 | 11/8 | 365/365 | `F861D082B957C6A4C037447F4AB70B03C803DFB15D8DAF33755074D0D0BFC36C` |
| opening-16-ply-11 | 11 | Player 2 | 2026432342 | 2030000016 | 5/11 | 278/299 | `CD7EEB994F91A527C96CBD1AC15EA88D49A8539AF963CEB4CF2A4FA82C0C5F48` |
| opening-17-ply-12 | 12 | Player 1 | 2026140339 | 2030000017 | 7/8 | 270/285 | `D379D24C65E5AD56FFEFF5184972D1D7A694468BCC39480D666F5086DD1027F2` |
| opening-18-ply-12 | 12 | Player 1 | 2026298719 | 2030000018 | 11/10 | 297/336 | `08355427F66E87D7CAA261B37BD48D0ED2DC383F4F17D69DDC51B6CA4DC5F9BF` |
| opening-19-ply-12 | 12 | Player 1 | 2026393747 | 2030000019 | 9/9 | 298/318 | `A89568089BD265D7D45E71B6D62786E84C704BEAABAD0DF0D0DC860D2EE9F9AF` |
| opening-20-ply-12 | 12 | Player 1 | 2026433342 | 2030000020 | 10/6 | 298/301 | `4732E86DBAC62A4C2797A271200224F06ACBA371EABFCEE2D8BC87A395727369` |
| opening-21-ply-13 | 13 | Player 2 | 2026149258 | 2030000021 | 15/16 | 312/334 | `6DAE0C403A9F4D5244C40DD2CF3E56F11C47D872700596015E0AB799FD13FF83` |
| opening-22-ply-13 | 13 | Player 2 | 2026228448 | 2030000022 | 16/13 | 349/370 | `104377774AFA0ED17816DE6EF71BDE5C3E5181B896D4EF8C449F9BAD0E1A6317` |
| opening-23-ply-13 | 13 | Player 2 | 2026299719 | 2030000023 | 13/9 | 316/349 | `9FC4F18ECA0E5AB3BFDC275744EADCA8208CEB8B06E3B2BBE0A03DBCF464FCDC` |
| opening-24-ply-13 | 13 | Player 2 | 2026347233 | 2030000024 | 5/5 | 273/296 | `31A1C30A0000C64C97507FAE9B854AEF702E0EF52144A59DFE9E4FA0239B0F17` |

## 6. スイートSHA-256と再現性

- 固定SHA-256: `C8FAD8DD46D0A6F5E3F0E4C06443E4AA0EF366D21C89504CF50793423E48DE26`
- 保存ファイルのSHA照合: PASS
- 同じ生成器版、ルール版、乱数版、マスターシードからの再生成: PASS
- 再生成JSONのバイト単位一致: PASS
- 固定SHAと異なるファイルの拒否: PASS

検証ログ: `TrainingArtifacts/NormalModelOpeningSuite/validate_suite.log`

## 7. 合法性及び復元検証

全24局面について次を確認した。

| 検査 | 結果 |
|---|---|
| 全着手の正式ルール適合 | PASS |
| 再生後の局面SHA-256 | 24/24一致 |
| 再生後の合法手集合 | 24/24一致 |
| 完全重複 | 0件 |
| 左右鏡像重複 | 0件 |
| 8～13手、各4局面 | PASS |
| 再開手番 | Player 1: 12、Player 2: 12 |
| 既に終局した局面 | 0件 |
| 即時Touchdown局面 | 0件 |
| 通常合法手がない陣営 | 0件 |
| 極端条件を超える採用局面 | 0件 |
| 陣営交換後の開始局面一致 | PASS |

## 8. UnityコンパイルとEditModeテスト

### 8.1 コンパイル

- Unity 2022.3.62f3
- コンパイルエラー: 0件
- 新規コードの警告: 0件
- 既存`Assets/Scripts/MdMap.cs:434`のCS1717警告: 1種類（ログ上2回）

既存警告は今回変更していない。

### 8.2 EditModeテスト

最終結果ファイル: `TrainingArtifacts/NormalModelOpeningSuite/editmode_results_final2.xml`

| 区分 | 合格 | 失敗 | スキップ |
|---|---:|---:|---:|
| 既存テスト | 149 | 0 | 0 |
| 新規テスト | 8 | 0 | 0 |
| 合計 | 157 | 0 | 0 |

新規テストは次を検査する。

1. 24局面、各手数4、再開手番12対12
2. 全局面の合法再生と品質条件
3. 完全重複・左右鏡像重複なし
4. 同条件再生成のバイト単位一致
5. 陣営交換で開始手列が変化しないこと
6. 24局面組単位の集計
7. 実運用Normalと同じ探索設定
8. 固定SHAと異なるスイートの拒否

## 9. 少数局動作確認

固定済みスイートの先頭2局面だけを使用し、陣営交換4局を実行した。結果を見て局面を変更していない。

| 局面 | 新モデル担当 | 勝者 | 終局 | 手数 | 時間 |
|---|---|---|---|---:|---:|
| opening-01-ply-8 | Player 1 | 新モデル | Touchdown | 79 | 148.862秒 |
| opening-01-ply-8 | Player 2 | 旧モデル | Touchdown | 87 | 161.211秒 |
| opening-02-ply-8 | Player 1 | 旧モデル | Touchdown | 72 | 167.009秒 |
| opening-02-ply-8 | Player 2 | 新モデル | Touchdown | 84 | 172.562秒 |

集計は次のとおりである。

- 新モデル: 2勝2敗、得点率50.0%
- Player 1担当: 1勝1敗
- Player 2担当: 1勝1敗
- 新2勝組: 0
- 1勝1敗組: 2
- 旧2勝組: 0
- 引き分け: 0
- 違法手: 0
- 探索失敗: 0
- 異常終了: 0
- 4局とも各探索64回を完了
- 4局の壁時計時間: 約2分53秒

これは機能の動作確認であり、新旧モデルの実力判定には使用しない。

動作確認中に外部から確認したUnity Working Setは約1.63GBだった。初回動作確認の`memory_usage.txt`は`Process`情報更新前の実装だったため0を記録した。この点は新規コード内で`Process.Refresh()`後に取得するよう修正し、コンパイルと全テストを再実行した。4局上限を守るため、メモリ記録だけを目的とした対局再実行は行っていない。

## 10. モデル確認

動作確認開始前にIDとSHA-256を照合し、両モデルを明示的に読み込んだ。

| モデル | ID | SHA-256 | 結果 |
|---|---|---|---|
| 新Normal | `policy-value-20261123_095119_171` | `934584573B863B367D14BFA6231362CA77003630255A036139C668240005502E` | PASS |
| 旧Normal | `policy-value-20261108_141751_482` | `34EA949BB803C58CB12C0A75242F39AC131BBF57378604D3CD2FC9FF6776D2B7` | PASS |

フォールバックは発生していない。

## 11. 保護対象のSHA-256照合

### 11.1 個別ファイル

| 保護対象 | 作業前後のSHA-256 | 結果 |
|---|---|---|
| 新Normal | `934584573B863B367D14BFA6231362CA77003630255A036139C668240005502E` | 一致 |
| 旧Normalバックアップ | `34EA949BB803C58CB12C0A75242F39AC131BBF57378604D3CD2FC9FF6776D2B7` | 一致 |
| PC-A champion | `934584573B863B367D14BFA6231362CA77003630255A036139C668240005502E` | 一致 |
| Hard | `B5825385BDE1CE6CA951ED432536506E509AA4E9AA018CA5EFA172EE760487BE` | 一致 |
| 学習途中checkpoint | `9994E78F57489B6FE195BEBE07E90DE1BF22CBE52FFD883931572FC4A89266A6` | 一致 |
| `iteration_state.json` | `A27381F0C4B8EB57D31D4133973752806A2B486517E67AD10BA0883EAF845EC8` | 一致 |
| 既存Editor評価コード | `C3BF958C60986B961CAC7116C7335BBF68F69C71E8B0B57A467004E46CC5FD71` | 一致 |
| 第3-B-1設計報告書 | `05D0F6296F3944D32F487270702C10420BAB71CBF3130A253E9E989F878FB540` | 一致 |

### 11.2 集合ダイジェスト

新規フォルダーを除外して、作業開始時に存在した集合を同じ相対パス順で再計算した。

| 対象 | ファイル数 | 作業前後のダイジェスト | 結果 |
|---|---:|---|---|
| 既存C# | 288 | `C916AF1FF305D977F5EBBD34BD3C50DD9FD1A35BCC2F13EB655C5E69571219EE` | 一致 |
| `Assets/Resources/AI` | 4 | `D3CE7866F2777900BAB96FCB761FFE7207A8ED5313DEC28C9ADB59E744381B68` | 一致 |
| 既存`TrainingArtifacts` | 125 | `9B11327D1CC204D962CC3C6727A5BF109B92EA503EDC58F5417DF24C8BD77392` | 一致 |
| 第3-A成功記録 | 10 | `C1D238CB36770F81825718F946B5CA2094A55157BE239D7F15C80D120905CF28` | 一致 |
| 旧Normalバックアップ一式 | 6 | `C3E04A8D71C08B61F983B44D56FD7C929AECE0FF79A3EDBAA469E1DF0F8E4565` | 一致 |

Easy AI、正式ルール、実運用AI、既存Editor評価コード、PC-A・PC-Bの学習成果、第3-A記録に変更はない。

## 12. 本評価の実行方法

承認後、PowerShellで次を実行する。出力先は未使用の新しいパスにする。

```powershell
& 'C:\Program Files\Unity\Hub\Editor\2022.3.62f3\Editor\Unity.exe' `
  -batchmode -quit `
  -projectPath 'C:\Users\pentr\5ryujin-5' `
  -executeMethod 'Goryujin.AI.OpeningSuite.NormalModelOpeningSuiteEvaluation.RunFullFromCommandLine' `
  -openingSuitePath 'TrainingArtifacts/NormalModelOpeningSuite/suite_v1/opening_suite.json' `
  -openingEvaluationOutput 'TrainingArtifacts/NormalModelOpeningSuite/run_STAGE3B3' `
  -openingWorkerCount 4 `
  -logFile 'C:\Users\pentr\5ryujin-5\TrainingArtifacts\NormalModelOpeningSuite\run_STAGE3B3_unity.log'
```

このメソッドは24局面を全て読み込み、各局面2局の48局を実行する。今回、このコマンドは実行していない。

## 13. 推奨並列数と所要時間

### 推奨並列数

- 既定値: 4
- 指定可能範囲: 1～20
- 推奨: 4

第3-Aの20並列では1局平均約56分だった。一方、今回の4並列では1局約2.5～2.9分で、全4局が約2分53秒で完了した。探索処理がCPUを強く使うため、このPCでは20並列が大きな競合を起こしていたと判断する。

### 本評価時間見積り

4並列では48局を12波で処理するため、今回の実測を単純換算すると約35分となる。局面による手数差、長時間局、保存処理を考慮し、**約35～60分**を推奨見積りとする。

20並列は安全上限として残しているが、速度面では推奨しない。並列数を変更した場合は実行マニフェストに保存される。

## 14. 第3-B-3段階へ進むための残存課題

1. ユーザーの承認を得て、固定SHA-256の24局面で48局本評価を実行する。
2. 本評価では4並列を使用し、実行マニフェストとメモリ値を確認する。
3. 48局完了後、違法手、探索失敗、異常終了、保護ハッシュを確認する。
4. 24局面組を単位に、得点率、陣営別成績、決着組、Bootstrap区間、無作為化検定を報告する。
5. 55%以上でも統計条件を満たさない場合は「改善傾向」に留める。
6. 55%未満でもモデルを戻さず、手数層、再開手番、局面特性、探索ログを調査する。
7. 初回動作確認の内部メモリログが0だったため、本評価開始直後に修正版の数値記録を確認する。外部監視では約1.63GBで安定していた。

以上により、第3-B-2段階の実装・検証を完了した。承認を得るまで48局本評価には進まない。
