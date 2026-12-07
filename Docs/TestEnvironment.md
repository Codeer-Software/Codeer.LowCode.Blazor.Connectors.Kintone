# テスト環境 (実物の kintone) の作り方

実物の kintone を相手にしたテスト (`Category=Live`) が通る環境を、何も無い状態から作る手順です。
担当者がこのリポジトリのフォルダで Claude Code を開き、Claude Code がこの文書を読んで、担当者と会話しながら進めることを想定しています。
前任者の環境 (接続先・アプリ・トークン) は使えない前提で書いています。

## Claude Code への進め方

- 「構築の手順」を上から順に進めます。各手順の「確かめ方」が通ってから次へ進みます
- 各手順の「担当者に聞くこと」は会話で確かめます。kintone の画面で分からない所は、担当者に見えている画面の項目名を聞いてから進めます。推測で設定を進めません
- **パスワード・API トークンの値は聞かない・表示しない・ログやリポジトリのファイルに書かない。** 担当者が自分で入力します (入れ方は「接続情報の置き方」)。サブドメインも、コマンドの出力・リポジトリのファイルに出しません
- アプリ ID・スペース ID は秘密ではありませんが、リポジトリのファイルには書きません (会話で担当者に伝えるのはかまいません)
- kintone がエラーを返したら、応答の `code` / `message` / `errors` を担当者に見せ、それに沿って直します (応答に秘密は入りません。ただし要求の URL・ヘッダーは出しません)
- この文書の手順で変えるのは kintone の環境と、Git 管理外の設定ファイルだけです。リポジトリのコード・`Source/Example/Design` のデザイン (メタ情報のファイルを含む) は変えません

## 1. この環境で何が動くようになるか

| テスト | プロジェクト | 件数 | kintone の環境 |
|---|---|---|---|
| 偽物の HTTP・モックが相手の単体・結合テスト | `Source/Codeer.LowCode.Blazor.Connectors.Kintone.Test` (`Category=Live` 以外) | 約 730 (2026-12-07 時点) | 要らない |
| 実物の kintone が相手のテスト | 同じプロジェクトの `LiveKintoneTest` (6 件) と `LiveKintoneEnvTest` (4 件) | 10 | 要る |
| 実物の kintone が相手のブラウザのテスト | `Source/Codeer.LowCode.Blazor.Connectors.Kintone.SeleniumTest` の `LiveKintoneBrowserTest` | 7 | 要る |

実物のテストは `[Explicit]` と `[Category("Live")]` が付いていて、`--filter Category=Live` で選んだときだけ動きます。
接続情報の環境変数が無いときは、失敗ではなく「スキップ (Ignore)」になります。環境ができたら、スキップが 0 件であることを確かめます。

テストごとに使うもの:

| テスト | 使う環境 |
|---|---|
| `LiveKintoneTest` (サンプルの読み取り・顧客の作成と更新と版の衝突と重複キー・空欄の検索・明細・添付) | Customer / Product / Order とサンプル。列の定義はリポジトリの `Source/Example/Design/ServerFiles/kintone.Kintone.metadata.json` を使う |
| `LiveKintoneEnvTest.パスワード認証` | パスワード認証の利用者と、Customer / Product / Order のサンプル |
| `LiveKintoneEnvTest.ゲストスペース` | ゲストスペースの中の顧客のアプリとサンプル `G-001` |
| `LiveKintoneEnvTest.件数の多いアプリのページ送り` | Bulk (10,050 件) |
| `LiveKintoneEnvTest.フォームを変えたあと古い定義のまま書く` | FormChange (テストの中でフォームを変え、最後に元に戻す) |
| `LiveKintoneBrowserTest` | Customer / Product / Order とサンプル。Example の Web アプリを起動して Chrome で操作する |

## 2. 要るもの

### kintone の環境

- **業務のデータが無い、テスト専用の kintone の環境**を使います。テストはレコードの作成・削除と、フォームの変更 (FormChange) をします
- 候補はサイボウズの **kintone 開発者ライセンス**です。cybozu developer network (cybozu.dev) の「開発者ライセンス」のページから申し込みます (`Docs/01_kintone_api_inventory.md` の参照先 [DEV] の URL)。
  2026-12 時点のそのページの記載: 無料・発行から 12 か月 (終了日の 3 日前までに申請すれば更新できる)・ユーザー 5 人・スタンダードコースとほぼ同等・1 人 1 環境・本番運用やデモサイトには使えない・1 つのアカウントを複数人で共有しない。
  条件は変わることがあるので、申し込む前に担当者がページで確かめます
- 前任者の環境が開発者ライセンスだったか・試用だったかは、リポジトリの文書には書かれていません
- 環境の期限が切れるとテストは通らなくなります。期限は担当者が控えておきます

### 担当者が先に決めること

- どの kintone の環境を使うか (誰の名義で申し込むか・期限)
- アプリを **REST API で作る (Claude Code がスクリプトで作る)** か、**画面で作る**か。API で作るには、アプリを作れる利用者のパスワード認証が要ります (下の手順 3)
- 環境の管理者の利用者と、テストで使う「パスワード認証の利用者」(一般の利用者) を誰にするか。ユーザー数に上限のある環境では人数を数えておきます

### 手元のマシン

- .NET 8 SDK と .NET 10 SDK (`.SeleniumTest` と Example の Web アプリが .NET 10)
- ブラウザのテストには Chrome (chromedriver は Selenium Manager が自動で取る)
- ブラウザのテストは Example の Web アプリを起動するので、CLB のライセンスを登録したマシンで動かします (`Docs/Example.md`)。登録のしかたはこのリポジトリには書かれていないので、担当者に確かめてもらいます
- Visual Studio は、このテストには要りません (WPF の `.Designer` と Example のデザイナを使うときだけ)

## 3. 構築の手順

### 手順 0. 環境の要らないテストが通ることを確かめる

- **担当者に聞くこと**: .NET 8 / .NET 10 の SDK と Chrome が入っているか
- **担当者が画面でやること**: なし
- **Claude Code がやること**: `Source` で `MSBUILDDISABLENODEREUSE=1 dotnet test Codeer.LowCode.Blazor.Connectors.Kintone.Test -m:1` を流す
- **確かめ方**: 失敗 0 件 (約 730 件成功)。実物のテストは選ばれていないので数に入らない

### 手順 1. kintone の環境を用意する

- **担当者に聞くこと**: 環境を新しく申し込むか、既にあるテスト専用の環境を使うか。その環境に業務のデータが無いこと
- **担当者が画面でやること**: 開発者ライセンスなら申し込み、届いた案内でログインする。管理者でログインできることを確かめる
- **Claude Code がやること**: なし (URL・ログイン名を聞かない)
- **確かめ方**: 担当者が管理者として kintone のポータルを開けた、と答える

### 手順 2. 利用者と、パスワード認証の条件をそろえる

テストには、パスワード認証 (`X-Cybozu-Authorization`) で REST API を呼べる利用者が要ります。kintone の仕様で、2 要素認証や SAML 認証だけのアカウントはパスワード認証を使えません (`Docs/Kintone.md`)。

- **担当者に聞くこと**:
  - パスワード認証の利用者を誰にするか (Customer / Product / Order を閲覧できる一般の利用者。前任者の環境では管理者とは別の一般の利用者だった)
  - その利用者と、手順 3 で API を使うなら管理者が、2 要素認証・SAML を使っていないか
  - 環境に IP アドレスの制限・Basic 認証が掛かっていないか (このコネクターは Basic 認証・クライアント証明書の環境に対応していない)
- **担当者が画面でやること** (cybozu.com 共通管理):
  - パスワード認証の利用者を作り、kintone を使えるようにする。メニューの場所は担当者に画面で確かめてもらう
  - 2 要素認証の設定を確かめる。前任者の環境では、共通管理の「2 要素認証の利用をユーザーに許可する」がオフだった (そのため 2 要素認証の利用者は作れず、未検証のまま)
- **Claude Code がやること**: なし
- **確かめ方**: 手順 10 の後で `LiveKintoneEnvTest.パスワード認証` が通ること (先に確かめたいときは、担当者がその利用者で kintone の画面にログインできること)

### 手順 3. アプリの作り方を決める (API で作るなら管理者の認証を渡す)

kintone の REST API で、アプリの作成 (`POST /k/v1/preview/app.json`)・フィールドの追加 (`POST /k/v1/preview/app/form/fields.json`)・運用環境への反映 (`POST /k/v1/preview/app/deploy.json`、反映の状況は `GET /k/v1/preview/app/deploy.json?apps[0]=<アプリID>`) ができます。
cybozu.dev のリファレンス (2026-12 に確認) では、**アプリの作成は API トークンでは呼べず** (パスワード認証など)、アプリの作成の権限が要ります。フィールドの追加と反映は API トークン (アプリ管理の権限) でも呼べます。
API トークンの発行は、このリポジトリで確かめた API が無いので、どちらの道でも画面で行います (手順 9)。

- **担当者に聞くこと**: API で作るか、画面で作るか。API なら、アプリを作れる管理者の利用者がパスワード認証を使えるか (手順 2)
- **担当者が画面でやること**: なし
- **担当者が端末でやること (API で作るときだけ)**: Claude Code を一度終了し、PowerShell で次を入れてから Claude Code を起動し直す (Claude Code の中のコマンドは、起動したときの環境変数を受け継ぐ)。値は会話に貼らない

  ```powershell
  $env:KINTONE_SETUP_HOST = 'https://<サブドメイン>.cybozu.com'
  $env:KINTONE_SETUP_USER = '<管理者のログイン名>'
  $env:KINTONE_SETUP_PASSWORD = Read-Host -MaskInput 'password'
  claude --continue
  ```

  この 3 つの環境変数はこの文書の構築の手順だけで使う名前です (テストは読みません)。
- **Claude Code がやること (API で作るときだけ)**: 値を表示せずに、3 つがあることだけを確かめる。以降の手順では次の関数を使う (スクラッチの .ps1 に書いて、同じ PowerShell の呼び出しの中で使う)

  ```powershell
  if (-not ($env:KINTONE_SETUP_HOST -and $env:KINTONE_SETUP_USER -and $env:KINTONE_SETUP_PASSWORD)) { throw 'KINTONE_SETUP_* が無い' }
  $script:KintoneHost = $env:KINTONE_SETUP_HOST.TrimEnd('/')
  $script:KintoneHeaders = @{ 'X-Cybozu-Authorization' = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes("$($env:KINTONE_SETUP_USER):$($env:KINTONE_SETUP_PASSWORD)")) }

  # $path は /k/v1/... (ゲストスペースは /k/guest/<スペースID>/v1/...)。失敗したら kintone の応答 (code・message・errors) だけを出す
  function Invoke-Kintone([string]$Method, [string]$Path, $Body = $null) {
      $p = @{ Method = $Method; Uri = $script:KintoneHost + $Path; Headers = $script:KintoneHeaders }
      if ($null -ne $Body) {
          $p.Body = [Text.Encoding]::UTF8.GetBytes(($Body | ConvertTo-Json -Depth 30))
          $p.ContentType = 'application/json; charset=utf-8'
      }
      try { Invoke-RestMethod @p } catch { throw "kintone: $($_.ErrorDetails.Message)" }
  }

  # 動作テスト環境の設定を運用環境に反映し、終わるまで待つ
  function Publish-KintoneApp([long]$AppId, [string]$Base = '/k/v1') {
      Invoke-Kintone POST "$Base/preview/app/deploy.json" @{ apps = @(@{ app = $AppId }) } | Out-Null
      for ($i = 0; $i -lt 120; $i++) {
          Start-Sleep -Seconds 1
          $status = (Invoke-Kintone GET "$Base/preview/app/deploy.json?apps[0]=$AppId").apps[0].status
          if ($status -eq 'SUCCESS') { return }
          if ($status -in 'FAIL', 'CANCEL') { throw "deploy $status" }
      }
      throw 'deploy timeout'
  }
  ```

- **確かめ方**: API なら `Invoke-Kintone GET '/k/v1/apps.json?limit=1'` がエラーにならない (出力は件数だけ見る。アプリ名などを並べない)。画面なら担当者がアプリを作れる (「アプリを作成」が出る) と答える

### 手順 4. Customer / Product / Order のアプリを作る

テストが前提にするフォームです。**フィールドコードと種類は、リポジトリのメタ情報のファイル (`Source/Example/Design/ServerFiles/kintone.Kintone.metadata.json`) とそろえます。**
`LiveKintoneTest` はこのファイルの定義のまま書くので、種類が違うと書き込みの前の突き合わせで `NotFound` のエラーになります。
アプリ名は自由です (表名は接続文字列の `Apps` で付ける)。作る順は Customer → Product → Order (Order のルックアップが Customer を参照するため)。

**Customer** (前任者の環境では「顧客」)

| フィールドコード | 種類 (API の type) | 項目名 | 設定 |
|---|---|---|---|
| `CustomerCode` | 文字列 (1 行) `SINGLE_LINE_TEXT` | 顧客コード | 必須・重複禁止 |
| `CustomerName` | 文字列 (1 行) `SINGLE_LINE_TEXT` | 顧客名 | 必須 |
| `Status` | ドロップダウン `DROP_DOWN` | 状態 | 選択肢 見込み / 取引中 / 休止 |
| `Rank` | ラジオボタン `RADIO_BUTTON` | ランク | 必須・選択肢 A / B / C |
| `Tags` | チェックボックス `CHECK_BOX` | タグ | 選択肢 重要 / 新規 / 要フォロー |
| `Website` | リンク `LINK` | Web サイト | |
| `Note` | 文字列 (複数行) `MULTI_LINE_TEXT` | メモ | |
| `CreditLimit` | 数値 `NUMBER` | 与信限度額 | |
| `Since` | 日付 `DATE` | 取引開始日 | 初期値は「レコード作成日」でもなしでもよい (テストはどちらでも通る。前任者の環境では「レコード作成日」) |
| `更新日時` | 更新日時 `UPDATED_TIME` | 更新日時 | アプリに最初からあるフィールド。Example のデザインがこのコードで使う |

**Product** (「商品」)

| フィールドコード | 種類 | 項目名 | 設定 |
|---|---|---|---|
| `ProductCode` | `SINGLE_LINE_TEXT` | 商品コード | 必須・重複禁止 |
| `ProductName` | `SINGLE_LINE_TEXT` | 商品名 | |
| `UnitPrice` | `NUMBER` | 単価 | |
| `Category` | `DROP_DOWN` | 分類 | 選択肢 文具 / 紙製品 / 事務機器 |
| `レコード番号` | レコード番号 `RECORD_NUMBER` | レコード番号 | 最初からあるフィールド。Example のデザインがこのコードで使う |

**Order** (「受注」)

| フィールドコード | 種類 | 項目名 | 設定 |
|---|---|---|---|
| `OrderNo` | `SINGLE_LINE_TEXT` | 受注番号 | 必須・重複禁止 |
| `CustomerCode` | `SINGLE_LINE_TEXT` (ルックアップ) | 顧客コード | ルックアップ: 関連付けるアプリ = Customer、コピー元 = `CustomerCode`、ほかのフィールドのコピー = `CustomerName` → `CustomerNameCopy` |
| `CustomerNameCopy` | `SINGLE_LINE_TEXT` | 顧客名 | ルックアップのコピー先 |
| `OrderDate` | 日付 `DATE` | 受注日 | |
| `Stage` | `DROP_DOWN` | 進捗 | 選択肢 仮 / 受注 / 出荷済 |
| `DeliveryAt` | 日時 `DATETIME` | 納品日時 | |
| `StartTime` | 時刻 `TIME` | 作業開始時刻 | |
| `Assignee` | ユーザー選択 `USER_SELECT` | 担当者 | |
| `Memo` | リッチエディター `RICH_TEXT` | メモ | |
| `Attachments` | 添付ファイル `FILE` | 添付ファイル | |
| `Lines` | テーブル `SUBTABLE` | 明細 | 中のフィールドは下の 4 つ |
| `Lines` の中 `Product` | `SINGLE_LINE_TEXT` | 商品 | ルックアップにしない (商品名の文字が入る) |
| `Lines` の中 `Quantity` | `NUMBER` | 数量 | |
| `Lines` の中 `UnitPrice` | `NUMBER` | 単価 | |
| `Lines` の中 `Subtotal` | 計算 `CALC` | 小計 | 計算式 `Quantity * UnitPrice` |
| `Total` | 計算 `CALC` | 合計 | 計算式 `SUM(Subtotal)` |
| `ステータス` | ステータス `STATUS` | ステータス | 最初からあるフィールド。Example のデザインがこのコードで使う。プロセス管理は有効にしなくてよい |

テストが確かめる計算: 明細 (数量 2・単価 480) の小計 960・合計 960、数量 3 の行と (数量 1・単価 100) の行で合計 1540 など。計算式は上のとおりにします。

最初からあるフィールド (`レコード番号`・`作成者`・`作成日時`・`更新者`・`更新日時`・`ステータス`・`作業者`・`カテゴリー`) のコードは、日本語の環境で作ったときの名前を前提にしています。
別の名前になっていたら、担当者に画面でフィールドコードを上の名前に変えてもらいます (Example のデザインが使うのは表の 3 つ。メタ情報のファイルにはほかのものも載っている)。

- **担当者に聞くこと**: (画面で作るとき) 作ったアプリの ID (アプリを開いた URL の `/k/` の後ろの数字。`Docs/Kintone.md`)
- **担当者が画面でやること (画面で作るとき)**: 上の表のとおりにアプリを作り、「アプリを公開」(更新) する。フィールドコードはフィールドの設定で入れる
- **Claude Code がやること (API で作るとき)**:
  1. アプリを作る: `Invoke-Kintone POST '/k/v1/preview/app.json' @{ name = '<アプリ名>' }` → 応答の `app` がアプリ ID
  2. フィールドを足す: `Invoke-Kintone POST '/k/v1/preview/app/form/fields.json' @{ app = <ID>; properties = <下の形> }`
  3. 反映する: `Publish-KintoneApp <ID>`。Order のルックアップは、Customer を反映してから足す
  4. 作ったアプリ ID を担当者に伝える (担当者が手順 10 で設定ファイルに書く)

  フィールドの設定の形 (cybozu.dev のフィールド追加の API のリファレンスに沿ったもの。キーとフィールドコードを同じにする):

  ```powershell
  function Opt([string[]]$labels) { $o = [ordered]@{}; for ($i = 0; $i -lt $labels.Count; $i++) { $o[$labels[$i]] = @{ label = $labels[$i]; index = "$i" } }; $o }

  $customer = [ordered]@{
      CustomerCode = @{ type = 'SINGLE_LINE_TEXT'; code = 'CustomerCode'; label = '顧客コード'; required = $true; unique = $true }
      CustomerName = @{ type = 'SINGLE_LINE_TEXT'; code = 'CustomerName'; label = '顧客名'; required = $true }
      Status       = @{ type = 'DROP_DOWN'; code = 'Status'; label = '状態'; options = (Opt '見込み', '取引中', '休止') }
      Rank         = @{ type = 'RADIO_BUTTON'; code = 'Rank'; label = 'ランク'; required = $true; defaultValue = 'A'; options = (Opt 'A', 'B', 'C') }
      Tags         = @{ type = 'CHECK_BOX'; code = 'Tags'; label = 'タグ'; options = (Opt '重要', '新規', '要フォロー') }
      Website      = @{ type = 'LINK'; code = 'Website'; label = 'Web サイト'; protocol = 'WEB' }
      Note         = @{ type = 'MULTI_LINE_TEXT'; code = 'Note'; label = 'メモ' }
      CreditLimit  = @{ type = 'NUMBER'; code = 'CreditLimit'; label = '与信限度額' }
      Since        = @{ type = 'DATE'; code = 'Since'; label = '取引開始日' }
  }
  $product = [ordered]@{
      ProductCode = @{ type = 'SINGLE_LINE_TEXT'; code = 'ProductCode'; label = '商品コード'; required = $true; unique = $true }
      ProductName = @{ type = 'SINGLE_LINE_TEXT'; code = 'ProductName'; label = '商品名' }
      UnitPrice   = @{ type = 'NUMBER'; code = 'UnitPrice'; label = '単価' }
      Category    = @{ type = 'DROP_DOWN'; code = 'Category'; label = '分類'; options = (Opt '文具', '紙製品', '事務機器') }
  }
  # Order は 2 回に分ける (1 回目: ルックアップ以外、2 回目: ルックアップ)
  $order1 = [ordered]@{
      OrderNo          = @{ type = 'SINGLE_LINE_TEXT'; code = 'OrderNo'; label = '受注番号'; required = $true; unique = $true }
      CustomerNameCopy = @{ type = 'SINGLE_LINE_TEXT'; code = 'CustomerNameCopy'; label = '顧客名' }
      OrderDate        = @{ type = 'DATE'; code = 'OrderDate'; label = '受注日' }
      Stage            = @{ type = 'DROP_DOWN'; code = 'Stage'; label = '進捗'; options = (Opt '仮', '受注', '出荷済') }
      DeliveryAt       = @{ type = 'DATETIME'; code = 'DeliveryAt'; label = '納品日時' }
      StartTime        = @{ type = 'TIME'; code = 'StartTime'; label = '作業開始時刻' }
      Assignee         = @{ type = 'USER_SELECT'; code = 'Assignee'; label = '担当者' }
      Memo             = @{ type = 'RICH_TEXT'; code = 'Memo'; label = 'メモ' }
      Attachments      = @{ type = 'FILE'; code = 'Attachments'; label = '添付ファイル' }
      Lines            = @{ type = 'SUBTABLE'; code = 'Lines'; label = '明細'; fields = [ordered]@{
          Product   = @{ type = 'SINGLE_LINE_TEXT'; code = 'Product'; label = '商品' }
          Quantity  = @{ type = 'NUMBER'; code = 'Quantity'; label = '数量' }
          UnitPrice = @{ type = 'NUMBER'; code = 'UnitPrice'; label = '単価' }
          Subtotal  = @{ type = 'CALC'; code = 'Subtotal'; label = '小計'; expression = 'Quantity * UnitPrice' } } }
      Total            = @{ type = 'CALC'; code = 'Total'; label = '合計'; expression = 'SUM(Subtotal)' }
  }
  $order2 = [ordered]@{
      CustomerCode = @{ type = 'SINGLE_LINE_TEXT'; code = 'CustomerCode'; label = '顧客コード'; lookup = @{
          relatedApp = @{ app = '<Customer のアプリID>' }; relatedKeyField = 'CustomerCode'
          fieldMappings = @(@{ field = 'CustomerNameCopy'; relatedField = 'CustomerName' }) } }
  }
  ```

  API で作るとき、日付の `defaultNowValue` は省略すると false (初期値なし) です (リファレンス)。
  kintone がエラー (`errors` に項目ごとの理由) を返したら、その項目だけ直して送り直します (この形はリファレンスに合わせたもので、実物で流したものではありません)。
- **確かめ方**: 手順 11 の「フォームの確かめ」で Customer / Product / Order が OK になる (API で作ったときは、手順 9 の前でも管理者の認証で `GET /k/v1/app/form/fields.json?app=<ID>` を読み、上の表のコードと種類があるかを数えて確かめられる)

### 手順 5. サンプルのレコードを入れる

テストが照らし合わせるレコードです。**テストは消さないので、一度入れれば残ります。** ほかのレコードは入れません (「顧客別の売上」の画面のテストは、この顧客が売上の上位 5 社に入ることを前提にしている)。

| アプリ | レコード |
|---|---|
| Customer | `CustomerCode` = `C-001`、`CustomerName` = `青葉商事株式会社`、`Rank` は何でもよい (必須) |
| Product | `ProductCode` = `P-001`、`ProductName` = `A4 コピー用紙 500 枚`、`UnitPrice` = 480 |
| Order | `OrderNo` = `SO-CLB-001`、`CustomerCode` = `C-001` (ルックアップで `CustomerNameCopy` = `青葉商事株式会社` が入る)、明細 1 行: `Product` = `A4 コピー用紙 500 枚` (商品名)・`Quantity` = 2・`UnitPrice` = 480 (小計 960・合計 960) |

文字は空白も含めてこのとおりにします (テストは完全一致で比べる。`A4 コピー用紙 500 枚` は半角の空白)。

- **担当者に聞くこと**: なし
- **担当者が画面でやること (画面で作るとき)**: 上のレコードを登録する。Order の顧客コードは「取得」でルックアップする
- **Claude Code がやること (API で作るとき)**: `POST /k/v1/record.json` で 1 件ずつ登録する。値の形は `@{ app = <ID>; record = @{ CustomerCode = @{ value = 'C-001' }; ... } }`。
  明細は `Lines = @{ value = @(@{ value = @{ Product = @{ value = 'A4 コピー用紙 500 枚' }; Quantity = @{ value = '2' }; UnitPrice = @{ value = '480' } } }) }`。
  ルックアップのキーを API で書くと kintone がコピーすることは、前任者が実物で確かめている (CLAUDE.md の「実物で確かめたこと」)
- **確かめ方**: Order の `SO-CLB-001` を読み、`CustomerNameCopy` が `青葉商事株式会社`・`Total` が 960 (API なら `GET /k/v1/records.json?app=<OrderのID>&query=<OrderNo = "SO-CLB-001" をエスケープ>` の 1 件。最終的には手順 12 の `LiveKintoneTest.サンプルを業務キーで読む`)

### 手順 6. Bulk のアプリ (10,050 件) を作る

ページ送り (offset 10000 の上限・`MaxRows` の超過・`$id` での読み進め) を確かめるアプリです。テストはメタ情報のファイルを使わず、フォームの設定を kintone から読みます (リポジトリのメタ情報のファイルに Bulk を足さない)。

| フィールドコード | 種類 | 設定 |
|---|---|---|
| `Code` | `SINGLE_LINE_TEXT` | 重複禁止 |
| `Num` | `NUMBER` | |
| `Day` | `DATE` | **初期値なし** (「レコード作成日」を外す) |

データ (テストの期待値から決まる): i = 1 ～ 10050 について `Code` = `B-` + i を 5 桁のゼロ埋め (`B-00001` ～ `B-10050`)、`Num` = i、`Day` = i が 100 の倍数なら空欄・それ以外は `2026-01-01`。
空欄は 100 件 (最初は `B-00100`)、値ありは 9,950 件、`Num` の合計は 50,506,275 になります。

- **担当者に聞くこと**: 登録を CSV の読み込み (画面) でするか、API でするか
- **担当者が画面でやること (画面のとき)**: アプリを作り、Claude Code が作った CSV をレコードの一覧から読み込む (読み込みのメニューの場所・文字コードの選び方は担当者に画面で確かめてもらう)
- **Claude Code がやること**:
  - アプリを作る (API なら手順 4 と同じ。`Day` は `@{ type = 'DATE'; code = 'Day'; label = 'Day'; defaultNowValue = $false }`)
  - CSV のとき: スクラッチのフォルダに `Code,Num,Day` の見出しと 10,050 行の CSV を作り、パスを担当者に伝える
  - API のとき: `POST /k/v1/records.json` に 100 件ずつ (1 要求 100 件まで) 101 回送る。管理者の認証で送る (Bulk のトークンは閲覧だけにするため)
- **確かめ方**: 件数 10,050・`Day` が空欄の件数 100 (API なら `GET /k/v1/records.json?app=<ID>&query=<Day = "" limit 1 をエスケープ>&totalCount=true` の `totalCount`)。最終的には手順 12 の `LiveKintoneEnvTest.件数の多いアプリのページ送り`

### 手順 7. FormChange のアプリを作る

フォームを変えたあとに古い定義のまま書いたときの動きを確かめるアプリです。フォームの変更 (`Removed` の削除・`Retyped` を数値に作り直す) と元に戻すのはテストが API で行うので、作るだけです。

| フィールドコード | 種類 | 設定 |
|---|---|---|
| `Code` | `SINGLE_LINE_TEXT` | 重複禁止 |
| `Removed` | `SINGLE_LINE_TEXT` | |
| `Retyped` | `SINGLE_LINE_TEXT` | |

レコードは要りません。

- **担当者に聞くこと**: (画面のとき) アプリ ID
- **担当者が画面でやること (画面のとき)**: アプリを作って公開する
- **Claude Code がやること (API のとき)**: 手順 4 と同じ要領で作って反映する
- **確かめ方**: 手順 11 の「フォームの確かめ」で FormChange が OK (3 つとも `SINGLE_LINE_TEXT`)

### 手順 8. ゲストスペースと、その中の顧客のアプリを作る

接続文字列の `GuestSpaceId` (`/k/guest/<スペースID>/v1`) を確かめるためのものです。テストはメタ情報のファイルを使わず、フォームの設定を kintone から読みます。

- 開発者ライセンスのページには、ゲストスペースを使える (ゲストユーザーのアカウントは作成から 30 日まで) とあります。テストにゲストユーザーは要りません
- アプリは Customer と同じ 9 つのフィールド (`CustomerCode` ～ `Since`。手順 4 の表と同じコード・種類・必須・重複禁止・選択肢)
- サンプル: `CustomerCode` = `G-001`、`CustomerName` = `ゲスト商事`、`Rank` は何でもよい

- **担当者に聞くこと**: スペース ID とアプリ ID (ゲストスペースのアプリの URL は `/k/guest/<スペースID>/<アプリID>/` の形。`Docs/Kintone.md`)
- **担当者が画面でやること**: ゲストスペースを作り、その中にアプリを作る (作り方の画面は担当者に確かめてもらう)。API でフィールドを足すなら、管理者がそのスペースのメンバーであることも確かめてもらう
- **Claude Code がやること (API のとき)**: アプリそのものは画面で作ってもらい、フィールドの追加・反映・サンプルの登録を、ゲストスペースの URL (`/k/guest/<スペースID>/v1/preview/app/form/fields.json`・`Publish-KintoneApp <ID> '/k/guest/<スペースID>/v1'`・`/k/guest/<スペースID>/v1/record.json`) で行う
- **確かめ方**: 手順 12 の `LiveKintoneEnvTest.ゲストスペース` (`G-001` の読み取り・一時レコードの作成と更新と削除・スペース ID なしでは読めないこと)

### 手順 9. API トークンを発行する

アプリごとに、アプリの設定の「API トークン」で発行し、**アプリの設定で「アプリを更新」を押して反映します** (`Docs/Kintone.md`)。トークンの値は担当者が手順 10 のファイルに直接貼り、会話には貼りません。

| 表名 | アクセス権 | 理由 |
|---|---|---|
| Customer | レコード閲覧・追加・編集・削除 | テストが一時の顧客を作って更新して消す。Order のルックアップの参照元としても読む |
| Product | レコード閲覧 | 読むだけ |
| Order | レコード閲覧・追加・編集・削除 | 一時の受注の作成・明細・添付・削除 |
| Bulk | レコード閲覧 | 読むだけ (前任者の環境でも閲覧だけ) |
| FormChange | レコード閲覧・追加・編集・削除・**アプリ管理** | テストがフォームを変えて元に戻す |
| ゲストの顧客 | レコード閲覧・追加・編集・削除 | 一時レコードの作成・更新・削除 |

主の接続文字列は 5 つのトークンを並べます (1 要求に付けられるのは 9 個まで。コネクターは毎回全部を付けて送る)。

- **担当者に聞くこと**: 6 つのアプリで発行して「アプリを更新」を押したか
- **担当者が画面でやること**: 上の表のとおりに発行して反映する
- **Claude Code がやること**: なし (トークンの値を聞かない)
- **確かめ方**: 手順 11 の「フォームの確かめ」(トークンでフォームの設定を読めるか)

### 手順 10. 接続情報を設定ファイルに書く

下の「接続情報の置き方」のとおりです。

- **担当者に聞くこと**: ファイルに値を書き終えたか
- **担当者が画面でやること**: なし。エディタで `Source/Example/Design/designer.settings.Development.json` を開き、`<...>` を自分で埋める
- **Claude Code がやること**: ファイルが無ければひな形を作る (ファイルが既にあれば中身を読まず、どのキーが要るかを担当者に伝える)。書き終えたら、値を表示せずにキーがそろっているかだけを確かめる
- **確かめ方**: 「接続情報の置き方」の確かめのコマンドが、4 つとも `ok` を出す

### 手順 11. フォームとトークンを確かめる

Claude Code が、接続文字列のトークンで各アプリのフォームの設定 (`GET /k/v1/app/form/fields.json`) を読み、フィールドコードと種類を突き合わせます。ホスト・トークンは出力しません。

```powershell
$s = Get-Content -LiteralPath 'Source/Example/Design/designer.settings.Development.json' -Raw | ConvertFrom-Json
$expected = @{
    Customer   = 'CustomerCode=SINGLE_LINE_TEXT,CustomerName=SINGLE_LINE_TEXT,Status=DROP_DOWN,Rank=RADIO_BUTTON,Tags=CHECK_BOX,Website=LINK,Note=MULTI_LINE_TEXT,CreditLimit=NUMBER,Since=DATE,更新日時=UPDATED_TIME'
    Product    = 'ProductCode=SINGLE_LINE_TEXT,ProductName=SINGLE_LINE_TEXT,UnitPrice=NUMBER,Category=DROP_DOWN,レコード番号=RECORD_NUMBER'
    Order      = 'OrderNo=SINGLE_LINE_TEXT,CustomerCode=SINGLE_LINE_TEXT,CustomerNameCopy=SINGLE_LINE_TEXT,OrderDate=DATE,Stage=DROP_DOWN,DeliveryAt=DATETIME,StartTime=TIME,Assignee=USER_SELECT,Memo=RICH_TEXT,Attachments=FILE,Lines=SUBTABLE,Lines.Product=SINGLE_LINE_TEXT,Lines.Quantity=NUMBER,Lines.UnitPrice=NUMBER,Lines.Subtotal=CALC,Total=CALC,ステータス=STATUS'
    Bulk       = 'Code=SINGLE_LINE_TEXT,Num=NUMBER,Day=DATE'
    FormChange = 'Code=SINGLE_LINE_TEXT,Removed=SINGLE_LINE_TEXT,Retyped=SINGLE_LINE_TEXT'
}
foreach ($pair in @(@($s.ConnectionStrings.Kintone, $null), @($s.ConnectionStrings.KintoneGuest, 'Customer'))) {
    $b = [System.Data.Common.DbConnectionStringBuilder]::new(); $b.ConnectionString = $pair[0]
    $base = $b['Host'].ToString().TrimEnd('/') + ($(if ($b.ContainsKey('GuestSpaceId')) { "/k/guest/$($b['GuestSpaceId'])/v1" } else { '/k/v1' }))
    $headers = @{ 'X-Cybozu-API-Token' = $b['ApiTokens'].ToString() }
    foreach ($app in $b['Apps'].ToString().Split(',')) {
        $table, $id = $app.Trim().Split(':')
        $label = $(if ($b.ContainsKey('GuestSpaceId')) { "Guest $table" } else { $table })
        try { $props = (Invoke-RestMethod -Headers $headers -Uri "$base/app/form/fields.json?app=$id").properties }
        catch { "$label : NG kintone: $($_.ErrorDetails.Message)"; continue }
        $actual = @{}
        foreach ($p in $props.PSObject.Properties) {
            $actual[$p.Name] = $p.Value.type
            if ($p.Value.type -eq 'SUBTABLE') { foreach ($q in $p.Value.fields.PSObject.Properties) { $actual["$($p.Name).$($q.Name)"] = $q.Value.type } }
        }
        $want = $(if ($pair[1]) { $expected[$pair[1]] } else { $expected[$table] })
        $bad = $want.Split(',') | Where-Object { $c, $t = $_.Split('='); $actual[$c] -ne $t } | ForEach-Object { "$_ (実際: $($actual[$_.Split('=')[0]]))" }
        if ($bad) { "$label : NG $($bad -join '; ')" } else { "$label : OK" }
    }
}
```

ゲストの顧客は `Customer` の期待のうち `更新日時` が無くてもかまいません (Example のデザインはゲストのアプリを使わない)。そこだけが NG なら OK とみなします。

- **確かめ方**: 主の 5 つのアプリとゲストの顧客が OK。`NG kintone: ...` は、トークンの権限・「アプリを更新」の押し忘れ・アプリ ID の誤りを疑う (応答の `code` を担当者に見せる)

### 手順 12. テストを流す

下の「テストの流し方と期待する結果」のとおりです。順は `.Test` の実物のテスト → `.SeleniumTest`。

- **確かめ方**: `.Test` の `Category=Live` が 10 件成功・スキップ 0、`.SeleniumTest` が 7 件成功

### 手順 13. 構築用の認証を片付ける

- **担当者がやること**: API で作ったときは、Claude Code を終了して `KINTONE_SETUP_*` の環境変数の無いシェルから起動し直す (環境変数はそのシェルを閉じれば消える)。構築のために管理者のパスワードを一時的なものにしていたなら変える
- **確かめ方**: Claude Code の中で `[bool]$env:KINTONE_SETUP_PASSWORD` が `False`

## 4. 接続情報の置き方

テストは環境変数で接続情報を受け取ります。値は Git 管理外の `Source/Example/Design/designer.settings.Development.json` (`.gitignore` 済み) に置き、テストを起動するコマンドの中で環境変数に移します。

| 環境変数 | ファイルのキー | 内容 | 使うテスト |
|---|---|---|---|
| `ConnectionStrings__Kintone` | `ConnectionStrings.Kintone` | 主の接続文字列。`Apps` = `Customer` / `Product` / `Order` / `Bulk` / `FormChange` | 全部 (ブラウザのテストは Customer / Product / Order だけを残して使う) |
| `ConnectionStrings__KintoneGuest` | `ConnectionStrings.KintoneGuest` | ゲストスペースの顧客のアプリの接続文字列 | `LiveKintoneEnvTest.ゲストスペース` |
| `LiveTest__KintoneUser` | `LiveTest.KintoneUser` | パスワード認証の利用者のログイン名 | `LiveKintoneEnvTest.パスワード認証` |
| `LiveTest__KintonePassword` | `LiveTest.KintonePassword` | その利用者のパスワード | 同上 |

ひな形 (Claude Code が作るのはここまで。`<...>` は担当者が埋める):

```json
{
  "ConnectionStrings": {
    "Kintone": "Provider=Kintone;Host=https://<サブドメイン>.cybozu.com;Apps=Customer:<ID>,Product:<ID>,Order:<ID>,Bulk:<ID>,FormChange:<ID>;ApiTokens=<Customerのトークン>,<Productのトークン>,<Orderのトークン>,<Bulkのトークン>,<FormChangeのトークン>",
    "KintoneGuest": "Provider=Kintone;Host=https://<サブドメイン>.cybozu.com;GuestSpaceId=<スペースID>;Apps=Customer:<ID>;ApiTokens=<ゲストの顧客のトークン>"
  },
  "LiveTest": {
    "KintoneUser": "<ログイン名>",
    "KintonePassword": "<パスワード>"
  }
}
```

- `Apps` の表名 (`Customer` など) はテストのコードが使う名前なので変えません。トークンの並びの順は問いません
- Example の Web アプリやデザイナを実物につないで手で動かすときは、このファイルに `Docs/Example.md` の形で `Main` と `DeployInfo` も書きます (テストには要りません)
- 一度書いたら、Claude Code はこのファイルの中身を読みません (下のコマンドのように、値を出さずに環境変数へ移すだけ)

書いたあとの確かめ (値は出さず、空でないことと `<` が残っていないことだけを見る):

```powershell
$s = Get-Content -LiteralPath 'Source/Example/Design/designer.settings.Development.json' -Raw | ConvertFrom-Json
@{ 'ConnectionStrings.Kintone' = $s.ConnectionStrings.Kintone; 'ConnectionStrings.KintoneGuest' = $s.ConnectionStrings.KintoneGuest
   'LiveTest.KintoneUser' = $s.LiveTest.KintoneUser; 'LiveTest.KintonePassword' = $s.LiveTest.KintonePassword }.GetEnumerator() |
    ForEach-Object { "$($_.Key): $(if ([string]::IsNullOrWhiteSpace($_.Value)) { 'empty' } elseif ($_.Value.Contains('<')) { 'placeholder' } else { 'ok' })" }
```

## 5. テストの流し方と期待する結果

PowerShell で、リポジトリのルートから流します (`Docs/Handover.md` と同じ形)。

```powershell
$s = Get-Content -LiteralPath 'Source/Example/Design/designer.settings.Development.json' -Raw | ConvertFrom-Json
$env:ConnectionStrings__Kintone = $s.ConnectionStrings.Kintone
$env:ConnectionStrings__KintoneGuest = $s.ConnectionStrings.KintoneGuest
$env:LiveTest__KintoneUser = $s.LiveTest.KintoneUser
$env:LiveTest__KintonePassword = $s.LiveTest.KintonePassword
cd Source
dotnet test Codeer.LowCode.Blazor.Connectors.Kintone.Test -m:1 --filter Category=Live
$env:MSBUILDDISABLENODEREUSE = '1'
dotnet build Codeer.LowCode.Blazor.Connectors.Kintone.SeleniumTest -m:1
dotnet test Codeer.LowCode.Blazor.Connectors.Kintone.SeleniumTest --no-build --filter Category=Live
```

環境変数は 1 回の PowerShell の呼び出しの中でだけ有効です。Claude Code が流すときは、移す行とテストの行を同じ呼び出しに入れます。

期待する結果:

- `.Test` (`Category=Live`): 10 件成功・スキップ 0。スキップがあれば、そのテストの環境変数が渡っていないか、主の接続文字列の `Apps` に `Bulk` / `FormChange` が無い
- `.SeleniumTest`: 7 件成功。`SeleniumTest` のビルドで Example の Web アプリ (`LowCodeApp.Server`) も一緒にビルドされる。テストは一時フォルダに SQLite と App.zip を作り、写したデザインのメタ情報を実物のアプリから作り直してから、空きポートで Web アプリを起動する (ログインは Example の SQLite の admin / admin で、kintone の利用者ではない)
- 失敗したら、テストの出力の `Kind` / `Status` / `Code` (kintone のエラーコード) を見る。ブラウザのテストは出力のホスト・トークンを伏せ、失敗の画面のスクリーンショットをテストの出力フォルダの `TestResults` に残す
- 1 つずつ流したいときは `--filter "Category=Live&FullyQualifiedName~LiveKintoneEnvTest"` のように絞る (この形の絞り方は前任者が流した記録が無いので、選ばれなければ `Category=Live` 全体で流す)

### 流した後に環境に残るもの・片付け方

| もの | どうなるか |
|---|---|
| 一時のレコード (`LT-<実行ID>-...` の顧客・受注・ゲストの顧客・FormChange のレコード) | テストの最後に消す。途中で止めたときは残る。次に流すと `LiveKintoneTest.前回の一時レコードが残っていない` が失敗して教えてくれる。残っていたら、受注 → 顧客の順に画面で消す (API なら `DELETE /k/v1/records.json`) |
| FormChange のフォーム | テストが `Removed` を消して `Retyped` を数値にし、最後に元に戻す。戻すのに失敗すると「フォームの復元」で失敗する。そのときは画面で `Removed` / `Retyped` を文字列 (1 行) に戻して公開する (手順 11 の確かめで OK になるまで) |
| アップロードしたが付かなかった添付 | kintone の一時保管領域に残り、kintone が 3 日で消す (CLAUDE.md) |
| 手元の一時フォルダ | `%TEMP%\KintoneSeleniumTest\<GUID>` (Web アプリを止めるときに消す)、`%TEMP%\kintone-live-<実行ID>`、`%TEMP%\clb-kintone-live-<GUID>` (添付の試しのファイル)。消えずに残ったら消してよい |
| サンプル (`C-001` / `P-001` / `SO-CLB-001` / `G-001`) と Bulk | 消さない (次の実行で使う) |

## 6. つまずく所

- **フィールドの種類の違い**: `LiveKintoneTest` はリポジトリのメタ情報のファイルの定義で書きます。作ったアプリの種類が違う (例: `Rank` をドロップダウンにした) と、書き込みの前の突き合わせで `NotFound` のエラーになり何も書きません。手順 11 で先に見つけます
- **リポジトリのメタ情報のファイルを更新しない**: デザイナの「Tools > kintone のメタ情報を更新」や `KintoneMetadataFile.UpdateAsync` を `Source/Example/Design` に向けて実行すると、主の接続文字列の `Apps` にある Bulk / FormChange まで書き込まれます。テストのためにこのファイルを変える必要はありません (ブラウザのテストは一時フォルダの写しで作り直す)
- **日付の初期値**: kintone は、作成で送らなかったフィールドに初期値を入れます (コネクターは作成で null の列を送らない)。`Customer.Since` が「レコード作成日」なら空のまま作っても日付が入ります。テストは作成後に空欄を書いて確かめるので通りますが、`Bulk.Day` は初期値なしにします
- **トークンの反映**: トークンの発行・権限の変更の後に「アプリを更新」を押さないと効きません
- **ルックアップのトークン**: Order への書き込みは Customer を参照します。主の接続文字列に Customer のトークン (閲覧以上) が並んでいないと書けません
- **フォームを変えた後のメタ情報**: kintone はフォームに無いフィールドコードの値を黙って捨てて成功を返します。コネクターは書き込みの前に今のフォームと突き合わせますが、今のフォームを 10 分持つので、フォームを変えた直後は効かないことがあります。テスト用のアプリのフォームを変えたら、手順 11 で確かめ直します
- **2 要素認証・SAML**: パスワード認証の利用者 (と API で作るときの管理者) が 2 要素認証・SAML を使っているとパスワード認証は通りません (違うパスワードと同じ 401 になる)。前任者の環境では 2 要素認証の利用を許可していなかったため、2 要素認証の利用者のテストはありません
- **ゲストスペースの URL**: ゲストスペースのアプリを通常の URL (`/k/v1`) で読むと 400 (GAIA_IL23) になります。`GuestSpaceId` を書き忘れていないかを見ます
- **最初からあるフィールドのコード**: `更新日時` / `レコード番号` / `ステータス` が別の名前だと、ブラウザのテストの画面がその列を読めません。手順 11 で見つけます
- **サンプルのほかにレコードを入れない**: 「顧客別の売上」のテストはサンプルの顧客が上位 5 社に入ることを前提にしています。Customer / Order にほかのデータを入れません
- **API の回数**: Bulk のテストは 1 万件を数回読みます (1 回 500 件ずつ)。kintone には 1 日の要求の上限があるので、短い間に何度も流さないようにします (上限の値は契約・環境によるので、担当者に確かめてもらう)
- **環境の期限**: 開発者ライセンスは 12 か月です。期限が切れたら更新するか、この文書で作り直します

## 7. 守ること

- **公開リポジトリです。** 実在のサブドメイン・URL・アプリ ID・スペース ID・ログイン名・API トークン・パスワードを、コード・テスト・文書・コミット・テストの出力の貼り付けに入れません
- 接続情報は `Source/Example/Design/designer.settings.Development.json` (Git 管理外) にだけ書きます。コミットしません。`git status` に出ていないことを確かめます
- 秘密 (トークン・パスワード) は担当者が自分でファイルに入れます。Claude Code は聞かない・表示しない・ログに書きません
- 業務のデータのある kintone の環境を使いません。顧客・利用者の実在の情報をテストのデータに使いません
- 実物で確かめていないことを「確認済み」と書きません。環境を作っていて分かったこと (画面の場所・API の形の違いなど) は、この文書を直して残します
