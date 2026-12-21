# KotorinToys連携（開発者向け）

## 管理用セットアップ

ルートと配布内の `tool.json` は同一で、`distributionStatus` は `published`。製品IDは `agent-tasktray-viewer`、AppIdは `KotorinToys.AgentTasktrayViewer`。共通Innoでユーザー別に登録し、`maintenance/KotorinToys.Maintenance.exe` とその依存を含める。アプリは .NET 10 Desktop x64 を使用する。

1. 採用コミットを隔離展開し、アプリをwin-x64のフレームワーク依存で発行する。定義・README・LICENSE・docs・configと、親の同一コミットから発行した自己完結型の保守ヘルパーとライセンスを含める。配布入力の機密検査を行う。
2. 親の `installers/product.iss` に製品名・AppId・版・入力・出力と `RestoreStoppedApp=1` を指定する。手動導入と管理導入で同じ `AgentTasktrayViewer-版-setup.exe` を使う。
3. 子のルートで `./scripts/New-ManagedManifest.ps1 -Payload <配布入力> -Distribution <セットアップのフォルダー>` を実行する。台帳とSHA-256一覧はセットアップと同じフォルダーに新規作成する。別の単体専用EXEを台帳に含めない。
4. 親はこの子コミットを採用し、カタログで定義の版・公開区分と `toolRoot` を反映する。公開後にリリース索引を再生成し、対象リポジトリのタグ、台帳とセットアップのURL・容量・SHA-256を照合する。子のGitHub Releaseだけでは本体の一覧に反映されない。

## 起動と管理

通常起動すると設定画面が開く。設定画面を閉じてもトレイに常駐する。すでに起動しているときに引数なしで起動すると、既存プロセスの設定画面を開く。

| 引数 | 用途 |
| --- | --- |
| `--startup` / `--hidden` | 設定画面を開かずに常駐する。二重起動でも画面を開かない |
| `--launch-origin standalone/host_manual/direct_task/via_kotorintoys` | 管理窓口へ起動経路を返す |
| `--settings-dir <フォルダー>` | 設定とClaude使用量キャッシュの保存先を分離する |
| `--passive` | 検証用。定期取得・初回CLI取得・Claude通知受信を行わない |

`--claude-statusline`は従来のClaude Code連携専用の引数で、管理用の通常起動とは分ける。
保存先を分離してもClaude自身の連携設定は分離されないため、隔離試験では連携を有効にしない。

同一ユーザー専用の名前付きパイプ`KotorinToys.<SID>.agent-tasktray-viewer`で共通契約2のstatus/show/stopに応答する。UIスレッドの応答、要求PID、期限を照合し、モーダル画面を表示している間は停止を拒否する。停止を受理すると、既存のExitThreadでトレイ・タイマー・受信窓口を終了する。
管理窓口にはKotorinToysの`contracts/ManagementEndpoint.cs`を使う。独立してビルドできるよう、同ファイルを製品に含めている。

新規設定では自動起動はOFFとする。既存MSIXの単体StartupTaskは保持する。未パッケージ版の自動起動はKotorinToys側で管理し、単体MSIXの予約と二重に有効化しない。今回はOSの予約・配布形式を変更しない。

```powershell
cd C:\develop\KotorinToys\tools\AgentTasktrayViewer
dotnet build AgentTasktrayViewer.sln -c Debug
dotnet test AgentTasktrayViewer.sln -c Debug --no-build
pwsh -File scripts/Test-Management.ps1
pwsh -File scripts/Test-Ui.ps1
```

管理連携試験は既存アプリが起動中なら開始しない。新しい専用設定で無表示起動・状態取得・設定画面表示・誤PID拒否・二重起動・正常停止を確認し、通常利用者の設定が変わっていないことも照合する。CLIの使用量取得・Claude通知受信・OSの自動起動登録は行わない。

UI試験は実際のメニューと設定画面を隔離データで検証する。結果はそれぞれ版別logsに出力する。インストーラーの生成やリリース公開はこれらの試験に含まれない。
