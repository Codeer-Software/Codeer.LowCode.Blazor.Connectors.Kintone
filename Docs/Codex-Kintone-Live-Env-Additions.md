# Codex への指示 — kintone 実環境テストの環境の追加

最初の指示書 (`Docs/ClaudeCode-Kintone-Live-Test.md`。接続先を書いてあるので Git 管理外) の範囲 (Customer / Product / Order の 3 アプリ・API トークン) の実環境テストは済みました
(テストは `Source/Codeer.LowCode.Blazor.Connectors.Kintone.Test/LiveKintoneTest.cs`。`dotnet test ... --filter Category=Live` で明示実行)。
次の項目は今の環境では確かめられないので、確認用の環境を追加してください。既存の 3 アプリとサンプル (C-001 / P-001 / SO-CLB-001) は変えないでください。

秘密 (パスワード・トークン) は今と同じく `Source/Example/Design/designer.settings.Development.json` (Git 管理外) にだけ書き、リポジトリのファイル・ログには書かないでください。
追加したものの名前 (アプリ ID・設定のキー名) はこのファイルの末尾の「追加した環境」に書いてください (秘密の値は書かない)。

## 1. パスワード認証の利用者 (ログインの確認)

`KintoneConnection.VerifyAccountAsync(loginName, password)` と、接続文字列の `User` / `Password` (API トークンの代わり) を確かめるため。

- 3 アプリを閲覧できる、2 要素認証・SAML を使わない kintone の利用者を 1 人用意する
- ログイン名とパスワードを `designer.settings.Development.json` の `LiveTest.KintoneUser` / `LiveTest.KintonePassword` に書く
- 可能なら 2 要素認証を有効にした利用者をもう 1 人 (`LiveTest.KintoneUser2fa` / `LiveTest.KintonePassword2fa`)。用意できなければ「不可」と書く

## 2. ゲストスペースのアプリ

接続文字列の `GuestSpaceId` (`/k/guest/<id>/v1`) を確かめるため。

- ゲストスペースを 1 つ作り、その中に Customer と同じフォーム (フィールドコードも同じ) のアプリを 1 つ作る。サンプルを 1 件 (`CustomerCode = G-001`、顧客名「ゲスト商事」)
- API トークン (閲覧・追加・編集・削除) を発行する
- 接続文字列を `ConnectionStrings.KintoneGuest` に書く (`Provider=Kintone;Host=...;GuestSpaceId=<id>;Apps=Customer:<アプリID>;ApiTokens=<トークン>`)

## 3. 件数の多いアプリ (ページ送りの境界)

offset 10000 の上限・`MaxRows` の超過・`$id` での読み進めを確かめるため。

- 新しいアプリ (表名 `Bulk`) を作る。フィールドは `Code` (文字列 1 行・重複禁止)・`Num` (数値)・`Day` (日付・**初期値なし**) の 3 つ
- CSV 読み込みで 10,050 件を登録する (`Code` = `B-00001` ～ `B-10050`、`Num` = 連番、`Day` は 100 件ごとに空欄)
- API トークン (閲覧のみ) を発行し、既存の `ConnectionStrings.Kintone` の `Apps` に `Bulk:<アプリID>`、`ApiTokens` にトークンを足す
- `Source/Example/Design/ServerFiles/kintone.Kintone.metadata.json` はこちらで更新するので触らない

## 4. フォームを変更する確認用のアプリ

フォームを変えたあと、古い定義のファイルのまま書いたときの動き (無くなったフィールド・種類の変わったフィールドへの書き込みが成功に見えないか) を確かめるため。

- 新しいアプリ (表名 `FormChange`) を作る。フィールドは `Code` (文字列 1 行・重複禁止)・`Removed` (文字列 1 行)・`Retyped` (文字列 1 行)
- API トークン (閲覧・追加・編集・削除・**アプリ管理**) を発行し、`ConnectionStrings.Kintone` の `Apps` / `ApiTokens` に足す
- フォームの変更 (`Removed` の削除・`Retyped` を数値に変更) はテストの中で行うので、作るだけでよい

## 参考: 今の環境で分かったこと

- 日付のフィールド `Customer.Since` は初期値が「レコード作成日」になっている。コネクターは作成で null の列を送らないので、空のまま作ったつもりでも作成日が入る。
  これは kintone の設定どおりの動きなので変えなくてよい (テストは作成後に空欄を書いて確かめている)

## 追加した環境

接続設定はすべて `Source/Example/Design/designer.settings.Development.json` にあります。

| 検証対象 | 追加した環境 | 設定と確認内容 |
|---|---|---|
| パスワード認証 | 閲覧用の一般ユーザー (ログイン名は設定ファイル) | `LiveTest.KintoneUser` / `LiveTest.KintonePassword`。パスワード認証による REST API 呼び出しでアプリ 1・2・3 のサンプルを読み取り済み。コネクターの `VerifyAccountAsync` は Claude Code の検証対象。 |
| 2要素認証 | 現設定では不可 | 共通管理の「2要素認証の利用をユーザーに許可する」がオフ。専用ユーザーと対応する設定キーは未作成。 |
| ゲストスペース | 「CLBコネクタ検証 ゲスト」スペース ID 1、ゲスト顧客アプリ ID 6 | `ConnectionStrings.KintoneGuest`。Customer と同じ9項目を設定。ゲスト用 API 経由で `G-001`「ゲスト商事」を読み取り済み。 |
| ページ送り | 「CLBテスト Bulk」アプリ ID 4 | `ConnectionStrings.Kintone` に `Bulk:4` と閲覧専用トークンを追加。`Code` は重複禁止、`Day` は初期値なし。 |
| フォーム変更 | 「CLBテスト FormChange」アプリ ID 5 | `ConnectionStrings.Kintone` に `FormChange:5` とレコード操作・アプリ管理用トークンを追加。初期フォームは文字列の `Code`（重複禁止）、`Removed`、`Retyped`。変更前の定義を取得してからテストを開始できる。 |

Bulk は CSV を読み、レコード API で登録しました。総件数 10,050 件、最大の `Num` に対応するコードは `B-10050` です。100 件ごとに `Day` を空欄にし、それ以外には `2026-01-01` を設定しました。日付空欄の検索結果は 100 件で、最初は `B-00100` でした。

Claude Code が Bulk / FormChange を列定義ファイル経由で使うときは、先にその定義を更新してください。
