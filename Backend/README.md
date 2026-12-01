# 五竜陣バックエンド

このバックエンドは、会員情報、公式対局結果、レーティングを一元管理します。
UnityとPhotonはレーティング情報を表示できますが、レーティングを直接変更してはいけません。

## 必要な環境

- .NET SDK 9
- PostgreSQL 17、またはDocker Composeを利用できるDocker Desktop

## ローカル環境での起動

`Backend/Goryujin.Api` ディレクトリで、次のコマンドを実行します。

```powershell
docker compose up -d
dotnet run --urls http://localhost:5080
```

アプリケーションは起動時に `Database/schema.sql` を適用します。
起動状態は次のコマンドで確認できます。

```powershell
Invoke-RestMethod http://localhost:5080/health
```

ローカル環境以外では、接続文字列をソースコードの外で設定してください。

```powershell
$env:ConnectionStrings__Goryujin = "Host=...;Database=...;Username=...;Password=...;SSL Mode=Require"
$env:Admin__ApiKey = "<32文字以上のランダムな文字列>"
dotnet run --urls http://0.0.0.0:5080
```

本番環境では、リバースプロキシを利用してHTTPS通信にしてください。
サービスを外部公開する前に、`docker-compose.yml` と接続文字列の両方に設定されている
開発用データベースパスワードを変更してください。

## 対局での役割

現在のUnity側の処理では、Player 2が対局ルームを作成します。そのため、役割は次のようになります。

- `POST /api/matches`: 認証済みの作成者がPlayer 2（後手）になります。
- `POST /api/matches/{matchId}/join`: 認証済みの参加者がPlayer 1（先手）になります。
- 勝者は `player1` または `player2` のどちらかです。引き分けはありません。

両プレイヤーは、同じ勝者と同じ棋譜のSHA-256ハッシュを送信します。
両者の報告が一致した場合にのみ、対局が確定します。
報告が一致しない場合は状態が `disputed`（要確認）となり、どちらのレーティングも変更されません。

## APIの利用手順

最初に会員を登録します。

```http
POST /api/auth/register
Content-Type: application/json

{"nickname":"Goryu","pin":"1234"}
```

ニックネームとPINでログインし、返されたアクセストークンをメモリ上に保持します。

```http
POST /api/auth/login
Content-Type: application/json

{"nickname":"Goryu","pin":"1234"}
```

Player 2として、参加者を待つ対局を作成します。

```http
POST /api/matches
Authorization: Bearer <token>
Content-Type: application/json

{"roomNumber":"1234","gameLevel":"STD","turnTime":60}
```

Player 1は、対局作成時に返された `matchId` を使って参加します。

```http
POST /api/matches/<matchId>/join
Authorization: Bearer <player1-token>
```

対局終了後、両プレイヤーが同じ内容の結果を送信します。

```http
POST /api/matches/<matchId>/results
Authorization: Bearer <token>
Content-Type: application/json

{"winner":"player2","recordHash":"<64文字の小文字SHA-256ハッシュ>"}
```

最初の結果報告を受信した時点では、対局は `playing` のままです。
2人目から一致する報告を受信すると、両会員の情報を1回のトランザクションで更新し、
2件のレーティング履歴を追加して、確定後のレーティングを返します。

## エンドポイント一覧

| メソッド | パス | 認証方法 |
| --- | --- | --- |
| GET | `/health` | 不要 |
| POST | `/api/auth/register` | 不要 |
| POST | `/api/auth/login` | 不要 |
| GET | `/api/members/me` | Bearerトークン |
| GET | `/api/members/ranking?limit=100` | 不要 |
| POST | `/api/matches` | Bearerトークン |
| POST | `/api/matches/{matchId}/join` | Bearerトークン |
| GET | `/api/matches/{matchId}` | 対局参加者 |
| POST | `/api/matches/{matchId}/results` | 対局参加者 |
| PUT | `/api/matches/{matchId}/record` | 対局参加者 |
| GET | `/api/records?limit=50` | 不要 |
| GET | `/api/records/{matchId}` | 不要 |
| POST | `/api/records/{matchId}/hide` | 対局当事者 |
| GET | `/api/admin/matches/disputed` | `X-Admin-Key` |
| POST | `/api/admin/matches/{matchId}/resolve` | `X-Admin-Key` |

棋譜は対局の`matchId`を主キーとして保存されます。同じ対局・同じ内容の再送は
成功扱いになり、同じ対局IDで異なる内容を保存しようとすると409になります。
一覧と詳細には、結果が確定した対局だけが公開されます。

報告が一致しなかった対局を運営が確定する場合は、`winner`、`recordHash`、
空ではない `reason`（裁定理由）が必要です。
操作内容は、データベースのトランザクションが確定する前に `admin_audit_log` へ記録されます。

## 動作確認

`Backend` ディレクトリで、次のコマンドを実行します。

```powershell
dotnet build Goryujin.Api/Goryujin.Api.csproj
dotnet run --project Goryujin.Api.SmokeTests/Goryujin.Api.SmokeTests.csproj
```

スモークテストに成功すると、次のメッセージが表示されます。

```text
All backend smoke tests passed.
```

### API総合テスト

PostgreSQLを起動してから、次のコマンドを実行します。
テストは一時的な専用スキーマを使用し、終了時にテストデータを削除します。

```powershell
dotnet run --project Goryujin.Api.IntegrationTests/Goryujin.Api.IntegrationTests.csproj
```

接続先を変更する場合は、先にテスト専用の接続文字列を設定します。

```powershell
$env:GORYUJIN_TEST_CONNECTION = "Host=localhost;Port=5432;Database=goryujin;Username=goryujin;Password=change-me"
```

成功すると、次のメッセージが表示されます。

```text
All backend integration tests passed.
```
