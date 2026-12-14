# 引き継ぎ

Codeer.LowCode.Blazor.Connectors.Kintone の作業を引き継ぐ人が、最初に読む文書です (2026-12-07 時点)。

## これは何か

Elaphos (旧称 Codeer.LowCode.Blazor・略称 CLB) のモジュールを、kintone のアプリに結び付けるコネクターです。
kintone をデータソースの 1 つとして登録すると、一覧・検索・詳細・保存がそのまま kintone のレコードの読み書きになります。

| パッケージ | 内容 |
|---|---|
| `Codeer.LowCode.Blazor.Connectors.Kintone.Server` | コネクター本体 (本体の `IDataSourceConnector` の実装)・kintone のアカウントの確認 |
| `Codeer.LowCode.Blazor.Connectors.Kintone` | 画面の添付ファイルのフィールド (添付ファイルを使うアプリだけ) |
| `Codeer.LowCode.Blazor.Connectors.Kintone.Designer` | デザイナのメニュー「Tools > kintone のメタ情報を更新」・AI 用の仕様 |

kintone の REST API を、アプリの API トークン (またはパスワード認証) で呼びます。
作りは先行のコネクター (FileMaker・NetSuite・Pleasanter 版) と同じ構成です。

## いまの状態

**0.1.0 を nuget.org に公開済みです。実物の kintone (開発用の環境) につないで、主な動作を確かめてあります。**

| 項目 | 状態 |
|---|---|
| 公開している版 | 0.1.0 (3 つとも)。依存は `Codeer.LowCode.Blazor` 1.3.76 / `Codeer.LowCode.Blazor.Designer` 1.3.76。pack の元はコミット 8bfb227 (その後のコミットはテストの追加だけで、パッケージの中身は同じ) |
| `.Test` (偽物の HTTP とモックが相手) | 730 件成功 (2026-12-07)。kintone の環境は要りません |
| `.Test` の実物のテスト (`Category=Live`) | 10 件成功 (`LiveKintoneTest` / `LiveKintoneEnvTest`) |
| `.SeleniumTest` (実物が相手のブラウザのテスト) | 7 件成功 (`LiveKintoneBrowserTest`)。モックが相手のブラウザのテストはありません |
| 実物での確認の範囲 | 条件と空の扱い・ページ送り (1 万件超)・エラーの形・楽観ロック・テーブル・ルックアップ・添付・パスワード認証・ゲストスペース・画面の主な操作。一覧は [CLAUDE.md](../CLAUDE.md) の「未検証・未実装」 |

まだ確かめていないこと (like の一致のしかた・文字列の否定と空欄・2 要素認証の利用者など) は [TODO.md](TODO.md) にあります。

## 準備

- Visual Studio (.NET デスクトップ開発。`.Designer` と Example のデザイナが WPF のため)
- .NET 8 SDK と .NET 10 SDK (`.SeleniumTest` と Example の Web アプリが .NET 10)
- ブラウザのテストには Chrome
- Example の Web アプリとデザイナを動かすには、CLB のライセンスを登録したマシン ([Example.md](Example.md))
- `NuGet.config` は置いていません。参照するパッケージは全部 nuget.org から取れるので、clone してすぐにビルドできます

### 手元に置くリポジトリ

| リポジトリ | 要るとき |
|---|---|
| このリポジトリ https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.Kintone | いつも。ビルドとテストはこれだけでできます (ほかのリポジトリのコードは参照していません) |
| マニュアル https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Manual | 読み出し・集計・書き込みの組み立てを変えるとき。本体がコネクターに渡すものの約束が [データソースのコネクターを作る](https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Manual/blob/main/JP/user_code/data_source_connector.md) にあります |
| FileMaker 版 https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.FileMaker | 条件の構文木・テストのハーネス・Example・Designer の結線の元 |
| NetSuite 版 https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.NetSuite | テーブル (親の JSON 配列の列) の元 |
| Pleasanter 版 https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.Pleasanter | 添付ファイルのフィールドの元 |
| Salesforce 版 https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Connectors.Salesforce | SeleniumTest の元 |
| CLB の本体 `Codeer.LowCode.Blazor` (社内のリポジトリ。公開していません) | 無くても作業できます。マニュアルに書いていない細かい所を確かめたいときだけ |

手本のリポジトリは、同じ規則の不具合を直すときに「同じ写しがほかにも無いか」を探すために使います。

### ビルドとテスト

Visual Studio なら `Source/Codeer.LowCode.Blazor.Connectors.Kintone.slnx` を開いて、ビルドとテスト エクスプローラーでの実行ができます。

コマンドなら次のとおりです (`.Designer` と `Example/LowCodeApp.Designer` は WPF なので、Visual Studio か、その MSBuild でビルドします)。

```bash
cd Source
MSBUILDDISABLENODEREUSE=1 dotnet test Codeer.LowCode.Blazor.Connectors.Kintone.Test -m:1
```

このテストは kintone の環境が無くても動きます。実物のテストは `[Explicit]` なので、ふだんの実行では動きません。

kintone の環境が無くても、モック (`dotnet run --project Source/Kintone.Mock`) につないで Example を動かせます ([Example.md](Example.md)・[KintoneMock.md](KintoneMock.md))。

### 実物を相手にしたテストの接続情報

実物のテストは、接続情報を環境変数で受け取ります。リポジトリには入れません。

| 環境変数 | 内容 |
|---|---|
| `ConnectionStrings__Kintone` | 主の接続文字列。`Apps` に `Customer` / `Product` / `Order` / `Bulk` / `FormChange` |
| `ConnectionStrings__KintoneGuest` | ゲストスペースのアプリの接続文字列 |
| `LiveTest__KintoneUser` / `LiveTest__KintonePassword` | パスワード認証の利用者 |

前任者は、これらの値を Git 管理外の `Source/Example/Design/designer.settings.Development.json` (`ConnectionStrings.Kintone` などのキー) に置き、テストを起動する PowerShell で環境変数に移していました (値は画面やログに出しません)。

```powershell
$s = Get-Content -LiteralPath 'Source/Example/Design/designer.settings.Development.json' -Raw | ConvertFrom-Json
$env:ConnectionStrings__Kintone = $s.ConnectionStrings.Kintone
$env:ConnectionStrings__KintoneGuest = $s.ConnectionStrings.KintoneGuest
$env:LiveTest__KintoneUser = $s.LiveTest.KintoneUser
$env:LiveTest__KintonePassword = $s.LiveTest.KintonePassword
cd Source
dotnet test Codeer.LowCode.Blazor.Connectors.Kintone.Test -m:1 --filter Category=Live
MSBUILDDISABLENODEREUSE=1 dotnet build Codeer.LowCode.Blazor.Connectors.Kintone.SeleniumTest -m:1
dotnet test Codeer.LowCode.Blazor.Connectors.Kintone.SeleniumTest --no-build --filter Category=Live
```

検証の環境の接続先と値は、このリポジトリにはありません。前任者からリポジトリの外で受け取るか、自分で検証の環境を作ります。
**環境の作り方 (テストが前提にするアプリ・フィールド・サンプル・トークンの権限・設定ファイルのひな形・片付け方) は [TestEnvironment.md](TestEnvironment.md) にあります。** Claude Code に「`Docs/TestEnvironment.md` に沿ってテスト環境を作って」と頼めば、会話しながら進められます。

## 読む順

1. この文書
2. [README.md](../README.md) と [Kintone.md](Kintone.md) — 利用者から見た使い方と制限
3. [CLAUDE.md](../CLAUDE.md) — 設計の全部 (なぜそうしたか・確認済みと未確認の一覧・リリースの手順)。Claude Code 用ですが、人が読む設計書でもあります
4. [TODO.md](TODO.md) — 残っている作業
5. [Example.md](Example.md)・[KintoneMock.md](KintoneMock.md) — サンプルとモックの動かし方

`01_kintone_api_inventory.md`・`02_kintone_connector_design.md` は、作り始める前の外部の調査資料です。`02` は提案であって決定ではありません (採らなかった点は CLAUDE.md の「決めてあること」)。
`Codex-Kintone-Live-Env-Additions.md` は、実物の検証の環境を足したときの指示書と、その結果です。

## 知っておくこと

### 定義は実行時に kintone へ取りに行かない

アプリとフィールドの定義は、デザイナのメニュー「Tools > kintone のメタ情報を更新」で作るファイル (デザインのプロジェクトの `ServerFiles/kintone.<データソース名>.metadata.json`) から読みます。
kintone のフォームを変えたら、メタ情報を更新してデザインを配り直します。

### フォームに無いフィールドへの書き込みを kintone は黙って捨てる

実物で分かったことです。定義が古いまま書くと、入力が保存されないのに成功に見えます。
そのため、書き込みの前に今のフォームと突き合わせ、合わなければ書かずにエラーにしています。今のフォームはアプリごとに 10 分持つので、フォームを変えてから最長 10 分はこの確かめが効かないことがあります (変えるなら `KintoneConnection.CurrentFormLifetime`)。

### 保存はレコードごとに確定する

kintone にトランザクションは無く、保存が途中で失敗しても書き込み済みのレコードは戻りません。書き込み済みのものは、本体が保存の結果 (`UnrevertedRecords`) に載せます。

### 集計と一部の読み出しはメモリで行う

kintone に集計・結合の API は無いので、条件に合う行を読んでコネクターが計算します。読む行数には上限 (`MaxRows`、既定 10000) があり、超えたら黙って切らずにエラーにします。

### 検証の環境のサンプルは消さない

実物のテストは、検証の環境のサンプル (`C-001` / `P-001` / `SO-CLB-001` など) と照らし合わせます。テストが作る一時レコードは最後に消しますが、途中で止めたときは残っていないかを確かめます。

## 次にやること

くわしくは [TODO.md](TODO.md)。

1. **実物で確かめていない項目を確かめる**。like の一致のしかた・文字列と選択肢の否定と空欄・重複禁止のフィールドを Id にしたときの削除と Id の変更・添付の上限など。分かったことは CLAUDE.md の「未検証・未実装」に移します
2. **画面とデザイナで見ていないことを見る**。kintone のアカウントでのログインの画面 (実物)・メニューからのメタ情報の更新 (実物)・自動保存のある画面での添付
3. **モックを相手にしたブラウザのテスト**を足す (今の SeleniumTest は実物が相手のものだけ)
4. 直したら 0.1.1 以降で公開します (手順は CLAUDE.md の「リリース」)

## 守ること

- **公開リポジトリです。** kintone の接続先 (サブドメイン)・ログイン名・API トークン・パスワードの実物を、コード・テスト・文書・コミットに入れません (例は `example.cybozu.com`)
- `Source/Example/Design/designer.settings.Development.json` と `Docs/ClaudeCode-Kintone-Live-Test.md` は、接続先を書くファイルなので Git 管理外にしてあります (`.gitignore`)。コミットしません
- 実物で確かめていないことを「確認済み」と書かない
- CLB の本体は、本体のリポジトリで変えます (このリポジトリの都合で直接は変えません)。足りない口は本体の担当に相談します
- ホストに置くべきもの (Controller など) をライブラリに持ち込みません (Example に置きます)
- 文書は日本語 (パッケージのリリースノートだけ英語)。会社名の表記は Codeer

## Claude Code で作業するとき

このリポジトリのフォルダで Claude Code を開けば、[CLAUDE.md](../CLAUDE.md) が自動で読み込まれ、設計・ビルドの手順・守ることが伝わります。準備は要りません。

- 最初の依頼は「`Docs/Handover.md` と `Docs/TODO.md` を読んで、現在地を教えて」で通じます
- 設計を変えた・実物で何かが分かったときは、CLAUDE.md も一緒に直させてください (次に開いたときの前提になります)
- 実物のテストを Claude Code に流させるときは、接続情報を環境変数で渡し、値を表示させないでください
