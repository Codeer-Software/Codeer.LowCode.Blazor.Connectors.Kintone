using Codeer.LowCode.Blazor.Connectors.Kintone.SeleniumTest.Harness;
using Codeer.LowCode.Blazor.Connectors.Kintone.SeleniumTest.PageObject;
using Codeer.LowCode.Blazor.Connectors.Kintone.Server;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.SeleniumDrivers;
using Codeer.LowCode.Blazor.SystemSettings;
using OpenQA.Selenium;
using System.Data.Common;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.Kintone.SeleniumTest.Live;

/// <summary>
/// 実物の kintone (検証用の環境) を相手に、Example の Web アプリの画面 (顧客・受注・明細・添付ファイル・顧客別の売上) を Chrome で操作する。
/// 明示的に選んだときだけ動く (dotnet test --filter Category=Live)。接続文字列は環境変数 ConnectionStrings__Kintone (公開リポなので実物の値はコードに書かない)。
/// Example/Design を一時フォルダに写し、写しのメタ情報 (ServerFiles/kintone.Kintone.metadata.json) を実物のアプリから作り直してから起動する (Example/Design は変えない)。
/// 使うアプリは接続文字列の Apps のうち Customer / Product / Order だけ。
/// 既存のレコードは読むだけ (サンプルの C-001・P-001・SO-CLB-001)。書き込みは実行ごとに作る LT-&lt;実行ID&gt; の顧客と受注だけで、途中で失敗しても消す (後始末はコネクターを直接使う)。
/// 接続文字列・ホスト・トークンはテストの出力に出さない (サーバーの出力は伏せてから出す)。
/// </summary>
[Explicit("実物の kintone につなぐ")]
[Category("Live")]
[NonParallelizable]
public class LiveKintoneBrowserTest
{
    const string DataSourceName = "Kintone";
    static readonly string[] Tables = ["Customer", "Product", "Order"];
    const string SeedCustomerCode = "C-001";
    const string SeedCustomerName = "青葉商事株式会社";
    const string SeedProductName = "A4 コピー用紙 500 枚";
    const string SeedOrderNo = "SO-CLB-001";

    KintoneConnector _connector = default!;
    AppServer? _app;
    IWebDriver? _driver;
    string _run = default!;
    readonly List<string> _secrets = new();
    readonly List<string> _tempFiles = new();

    IWebDriver Driver => _driver!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        var source = Environment.GetEnvironmentVariable("ConnectionStrings__Kintone") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(source)) Assert.Ignore("ConnectionStrings__Kintone が無い");

        Selenium.StandardControls.Settings.DefaultWaitTime = WebDriverManager.WaitTimeout;
        _run = DateTime.UtcNow.ToString("MMddHHmmss");
        string connectionString;
        KintoneConnection connection;
        try
        {
            var builder = new DbConnectionStringBuilder { ConnectionString = source };
            //Example のデザインが使うアプリだけにする (検証用のほかのアプリは外す)
            builder["Apps"] = string.Join(",", builder["Apps"].ToString()!.Split(',').Select(e => e.Trim()).Where(e => Tables.Contains(e.Split(':')[0])));
            connectionString = builder.ConnectionString;
            _secrets.Add(builder["Host"].ToString()!);
            if (Uri.TryCreate(builder["Host"].ToString(), UriKind.Absolute, out var uri)) _secrets.Add(uri.Host);
            if (builder.TryGetValue("ApiTokens", out var tokens)) _secrets.AddRange(tokens.ToString()!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (builder.TryGetValue("Password", out var password)) _secrets.Add(password.ToString()!);
            connection = KintoneConnection.FromDataSources([new DataSource { Name = DataSourceName, DataSourceType = DataSourceType.Connector, ConnectionString = connectionString }]).Single();
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            //接続文字列の中身を出さない
            throw new InvalidOperationException("ConnectionStrings__Kintone を kintone の接続文字列として読めない");
        }

        try
        {
            string? designCopy = null;
            _app = await AppServer.StartAsync(connectionString, editDesign: async dir =>
            {
                //写しのメタ情報を実物のアプリから作り直す
                await KintoneMetadataFile.UpdateAsync(connection, dir);
                designCopy = dir;
            });
            //画面と同じ定義で直接読む (確かめと後始末)
            _connector = new KintoneConnector(connection, KintoneMetadataFile.FromProject(designCopy!));
            _driver = WebDriverManager.CreateChrome();
            Driver.Url = _app.BaseUrl;
            Driver.AttachLoginForm().Login("admin", "admin");
            Driver.WaitUntil(() => !Driver.Url.Contains("login.html", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e)
        {
            _driver?.Quit();
            _app?.Dispose();
            throw new InvalidOperationException(Redact(e.ToString()));
        }
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _driver?.Quit();
        _driver?.Dispose();
        //後始末はメタ情報 (デザインの写し) があるうちに
        if (_connector != null) await CleanupAsync();
        _app?.Dispose();
    }

    [TearDown]
    public void TearDown()
    {
        foreach (var file in _tempFiles) File.Delete(file);
        _tempFiles.Clear();
        WebDriverManager.SaveScreenshotIfFailed(_driver);
        if (TestContext.CurrentContext.Result.Outcome.Status == NUnit.Framework.Interfaces.TestStatus.Failed && _app != null)
            TestContext.Out.WriteLine(Redact(_app.Log));
    }

    // ---------------------------------------------------------------- シナリオ

    [Test, Order(1)]
    public void サンプルの顧客を検索し_詳細にこの顧客の受注が出る()
    {
        var detail = OpenCustomer(SeedCustomerName, SeedCustomerCode);
        Driver.WaitUntil(() => detail.CustomerName.Input.Text == SeedCustomerName);
        Driver.WaitUntil(() => Rows(detail.Orders).Any(e => e.OrderNo.Text == SeedOrderNo));
        Digits(Rows(detail.Orders).Single(e => e.OrderNo.Text == SeedOrderNo).Total.Text).Is("960");
    }

    [Test, Order(2)]
    public void サンプルの受注を顧客名で検索し_詳細に顧客と明細と合計が出る()
    {
        //リンク越しの項目 (顧客名) で検索する
        WebDriverManager.Navigate(Driver, _app!.BaseUrl, "/Main/Order");
        var page = Driver.AttachOrderListPage();
        page.Search.Fields.CustomerName.Text.Edit("青葉商事");
        page.Search.Search.Click();
        WebDriverManager.WaitLoading(Driver);
        var row = Driver.WaitUntil(() => Rows(page.List).FirstOrDefault(e => e.OrderNo.Text == SeedOrderNo))!;
        row.CustomerName.Text.Is(SeedCustomerName);
        Digits(row.Total.Text).Is("960");

        row.NavigateToDetail.Click();
        var detail = Driver.AttachOrderDetailPage().Detail;
        Driver.WaitUntil(() => detail.OrderNo.Input.Text == SeedOrderNo);
        Driver.WaitUntil(() => ValueOrText(detail.Customer).Contains(SeedCustomerName));
        ValueOrText(detail.CustomerNameCopy).Is(SeedCustomerName);
        Driver.WaitUntil(() => detail.Lines.Items.Count == 1);
        var line = detail.Lines.Items.GetItem(0);
        line.Product.Select.Text.Is(SeedProductName);
        Digits(line.Quantity.Input.Text).Is("2");
        Digits(line.UnitPrice.Input.Text).Is("480");
        Digits(ValueOrText(line.Subtotal)).Is("960");
        Digits(ValueOrText(detail.Total)).Is("960");
    }

    [Test, Order(3)]
    public async Task 一時の顧客を画面で作成し_更新できる()
    {
        var code = $"LT-{_run}-BC";
        var name = $"ブラウザテスト {_run}";

        //作成 (Id は顧客コードの手入力)
        WebDriverManager.Navigate(Driver, _app!.BaseUrl, "/Main/Customer");
        Driver.AttachCustomerListPage().Create.Click();
        var create = Driver.AttachCustomerDetailPage().Detail;
        //新規の画面は描き直されることがあるので、入力が残るまでやり直す
        Driver.WaitUntil(() =>
        {
            create.Id.Input.Edit(code);
            return create.Id.Input.Text == code;
        });
        create.CustomerName.Input.Edit(name);
        create.Rank.Select.Edit("B");
        create.CreditLimit.Input.Edit("1200");
        var error = Driver.WaitSavedOrError(() => create.SubmitButton.Submit.Click(), () => ReadCustomer(code) != null);
        Redact(error ?? string.Empty).Is(string.Empty);
        var created = ReadCustomer(code)!;
        created.Name.Is(name);
        created.CreditLimit.Is(1200m);

        //更新 (楽観ロックつき)
        var update = OpenCustomer(name, code);
        update.Note.TextArea.Edit("画面から更新");
        update.CreditLimit.Input.Edit("3400");
        error = Driver.WaitSavedOrError(() => update.SubmitButton.Submit.Click(), () => ReadCustomer(code)?.CreditLimit == 3400m);
        Redact(error ?? string.Empty).Is(string.Empty);
        ReadCustomer(code)!.Note.Is("画面から更新");
        await Task.CompletedTask;
    }

    [Test, Order(4)]
    public async Task 一時の受注に画面で明細を足し_合計が出て_行を消せる()
    {
        var orderNo = $"LT-{_run}-BO1";
        await InsertOrderAsync(orderNo);

        //明細を 1 行足す
        var add = OpenOrder(orderNo);
        Driver.WaitUntil(() => ValueOrText(add.CustomerNameCopy) == SeedCustomerName);
        add.Lines.Create.Click();
        Driver.WaitUntil(() => add.Lines.Items.Count == 1);
        var line = add.Lines.Items.GetItem(0);
        line.Product.Select.Edit(SeedProductName);
        line.Quantity.Input.Edit("3");
        line.UnitPrice.Input.Edit("480");
        var error = Driver.WaitSavedOrError(() => add.SubmitButton.Submit.Click(), () => ReadOrder(orderNo)!.Lines.Count == 1);
        Redact(error ?? string.Empty).Is(string.Empty);
        var saved = ReadOrder(orderNo)!;
        saved.Lines.Single().Is((SeedProductName, 3m, 480m));
        saved.Total.Is(1440m);

        //読み直すと小計と合計 (kintone の計算) が出る。もう 1 行足して最初の行を変える
        var edit = OpenOrder(orderNo);
        Driver.WaitUntil(() => edit.Lines.Items.Count == 1 && Digits(ValueOrText(edit.Lines.Items.GetItem(0).Subtotal)) == "1440");
        Digits(ValueOrText(edit.Total)).Is("1440");
        edit.Lines.Items.GetItem(0).Quantity.Input.Edit("1");
        edit.Lines.Create.Click();
        Driver.WaitUntil(() => edit.Lines.Items.Count == 2);
        var second = Rows(edit.Lines).Single(e => Digits(e.Quantity.Input.Text).Length == 0);
        second.Product.Select.Edit(SeedProductName);
        second.Quantity.Input.Edit("5");
        second.UnitPrice.Input.Edit("100");
        error = Driver.WaitSavedOrError(() => edit.SubmitButton.Submit.Click(), () => ReadOrder(orderNo)!.Lines.Count == 2);
        Redact(error ?? string.Empty).Is(string.Empty);
        saved = ReadOrder(orderNo)!;
        saved.Lines.OrderBy(e => e.Quantity).Is([(SeedProductName, 1m, 480m), (SeedProductName, 5m, 100m)]);
        saved.Total.Is(980m);

        //行を消す
        var remove = OpenOrder(orderNo);
        Driver.WaitUntil(() => remove.Lines.Items.Count == 2);
        Rows(remove.Lines).Single(e => Digits(e.Quantity.Input.Text) == "5").Delete.Click();
        Driver.WaitUntil(() => remove.Lines.Items.Count == 1 || HasMessageBox());
        if (HasMessageBox()) Driver.ClickMessageBoxButton(0);
        Driver.WaitUntil(() => remove.Lines.Items.Count == 1);
        error = Driver.WaitSavedOrError(() => remove.SubmitButton.Submit.Click(), () => ReadOrder(orderNo)!.Lines.Count == 1);
        Redact(error ?? string.Empty).Is(string.Empty);
        ReadOrder(orderNo)!.Total.Is(480m);
    }

    [Test, Order(5)]
    public async Task 一時の受注に画面で添付を足してダウンロードし_消してから受注を削除する()
    {
        var orderNo = $"LT-{_run}-BO2";
        await InsertOrderAsync(orderNo);

        //ファイルを足す (日本語の名前のテキストとバイナリを 1 回で)
        var text = NewTempFile($"添付_{_run}.txt", "added from selenium (kintone) 日本語");
        var binary = NewTempFile($"binary_{_run}.bin", null);
        var textName = Path.GetFileName(text);
        var binaryName = Path.GetFileName(binary);
        var detail = OpenOrder(orderNo);
        Files.FindElement(By.CssSelector("input[type='file']")).SendKeys(text + "\n" + binary);
        Driver.WaitUntil(() => Files.Text.Contains(textName) && Files.Text.Contains(binaryName) && Files.FindElements(By.CssSelector(".badge.bg-info")).Count == 2);
        var error = Driver.WaitSavedOrError(() => detail.SubmitButton.Submit.Click(), () => ReadOrder(orderNo)!.Files.Count == 2);
        Redact(error ?? string.Empty).Is(string.Empty);
        ReadOrder(orderNo)!.Files.OrderBy(e => e, StringComparer.Ordinal).Is(new[] { textName, binaryName }.OrderBy(e => e, StringComparer.Ordinal));

        //一覧にファイル名が並ぶ
        var list = SearchOrder(orderNo);
        Driver.WaitUntil(() => Rows(list.List).Any(e => e.OrderNo.Text == orderNo && e.Attachments.Text.Contains(textName) && e.Attachments.Text.Contains(binaryName)));

        //開き直すとダウンロードのリンクになり、中身が同じ (権限を確かめるダウンロードの口を通る)
        OpenOrder(orderNo);
        Driver.WaitUntil(() => LinkNames().Contains(textName) && LinkNames().Contains(binaryName));
        Driver.FetchBytes(Href(textName)).Is(File.ReadAllBytes(text));
        Driver.FetchBytes(Href(binaryName)).Is(File.ReadAllBytes(binary));
        //このレコードのものでない fileKey は読めない
        var wrong = Driver.Fetch(System.Text.RegularExpressions.Regex.Replace(Href(textName), "key=[^&]+", "key=00000000000000000000"));
        wrong.Status.IsNot(200L);

        //テキストを消す
        FileRow(textName).FindElement(By.CssSelector("button:has(i.bi-trash)")).Click();
        Driver.WaitUntil(() => FileRow(textName).FindElements(By.CssSelector(".badge.bg-danger")).Count == 1);
        error = Driver.WaitSavedOrError(() => Driver.AttachOrderDetailPage().Detail.SubmitButton.Submit.Click(), () => ReadOrder(orderNo)!.Files.Count == 1);
        Redact(error ?? string.Empty).Is(string.Empty);
        ReadOrder(orderNo)!.Files.Single().Is(binaryName);

        //受注を削除 (一覧の削除)
        list = SearchOrder(orderNo);
        var row = Driver.WaitUntil(() => Rows(list.List).FirstOrDefault(e => e.OrderNo.Text == orderNo))!;
        row.Delete.Click();
        Driver.ClickMessageBoxButton(0);
        Driver.WaitUntil(() => ReadOrder(orderNo) == null);
    }

    [Test, Order(6)]
    public void 顧客別の売上の集計が出る()
    {
        WebDriverManager.Navigate(Driver, _app!.BaseUrl, "/");
        Driver.WaitUntil(() => Driver.FindElements(By.LinkText("顧客別の売上")).FirstOrDefault())!.Click();
        WebDriverManager.WaitLoading(Driver);
        //集計に失敗するとエラーのトーストが出る。サンプルの顧客の名前が出るまで待つ
        Driver.WaitUntil(() =>
        {
            var message = Driver.FindElements(By.CssSelector(".toast-error .toast-message")).Select(e => e.Text).FirstOrDefault(e => e.Length > 0);
            if (message != null) throw new AssertionException("集計のエラー: " + Redact(message));
            return Driver.FindElement(By.TagName("article")).Text.Contains(SeedCustomerName);
        });
    }

    [Test, Order(7)]
    public async Task 一時の顧客と受注を消すと残らない()
    {
        await CleanupAsync();
        (await SelectIdsAsync("Order", "OrderNo")).Count.Is(0);
        (await SelectIdsAsync("Customer", "CustomerCode")).Count.Is(0);
    }

    // ---------------------------------------------------------------- 画面の道具

    IWebElement Files => Driver.FindElement(By.CssSelector("[data-name='Attachments']"));

    List<string> LinkNames() => Files.FindElements(By.TagName("a")).Select(e => e.Text).ToList();

    string Href(string name) => Files.FindElements(By.TagName("a")).Single(e => e.Text == name).GetAttribute("href")!;

    IWebElement FileRow(string name) => Files.FindElements(By.CssSelector("div.d-flex")).Single(e => e.Text.Contains(name));

    bool HasMessageBox() => Driver.FindElements(By.CssSelector(".modal.show[data-system='message-box']")).Count != 0;

    static string Digits(string text) => new(text.Where(char.IsDigit).ToArray());

    //入力欄ならその値、表示だけならその文字
    static string ValueOrText(IWebElement field)
    {
        var inputs = field.FindElements(By.CssSelector("input, textarea"));
        return inputs.Count != 0 ? inputs[0].GetAttribute("value") ?? string.Empty : field.Text;
    }

    static List<T> Rows<T>(ListFieldDriver<T> list) where T : ListLayoutBase
        => Enumerable.Range(0, list.Items.Count).Select(list.Items.GetItem).ToList();

    //メニューの「顧客」の一覧で顧客名 (部分一致) を検索し、その顧客コードの行の詳細を開く
    CustomerDetailLayout OpenCustomer(string name, string code)
    {
        WebDriverManager.Navigate(Driver, _app!.BaseUrl, "/Main/Customer");
        var page = Driver.AttachCustomerListPage();
        page.Search.Fields.CustomerName.Text.Edit(name);
        page.Search.Search.Click();
        WebDriverManager.WaitLoading(Driver);
        var row = Driver.WaitUntil(() => Rows(page.List).FirstOrDefault(e => e.Id.Text == code))!;
        row.NavigateToDetail.Click();
        var detail = Driver.AttachCustomerDetailPage().Detail;
        Driver.WaitUntil(() => detail.CustomerName.Input.Text == name);
        return detail;
    }

    OrderListPage SearchOrder(string orderNo)
    {
        WebDriverManager.Navigate(Driver, _app!.BaseUrl, "/Main/Order");
        var page = Driver.AttachOrderListPage();
        page.Search.Fields.OrderNo.Text.Edit(orderNo);
        page.Search.Search.Click();
        WebDriverManager.WaitLoading(Driver);
        return page;
    }

    OrderDetailLayout OpenOrder(string orderNo)
    {
        var page = SearchOrder(orderNo);
        var row = Driver.WaitUntil(() => Rows(page.List).FirstOrDefault(e => e.OrderNo.Text == orderNo))!;
        row.NavigateToDetail.Click();
        var detail = Driver.AttachOrderDetailPage().Detail;
        Driver.WaitUntil(() => detail.OrderNo.Input.Text == orderNo);
        return detail;
    }

    //一時ファイル (text が null ならバイナリ)
    string NewTempFile(string name, string? text)
    {
        var dir = Path.Combine(Path.GetTempPath(), "clb-kintone-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        if (text == null) File.WriteAllBytes(path, Enumerable.Range(0, 300).Select(e => (byte)e).ToArray());
        else File.WriteAllText(path, text);
        _tempFiles.Add(path);
        return path;
    }

    // ---------------------------------------------------------------- 実物を直接読む・書く (準備・確かめ・後始末)

    static ConnectorColumnRef Col(string name) => new() { Name = name };

    static ConnectorCompareCondition Eq(string column, object value) => new() { Column = Col(column), Comparison = ConnectorComparison.Equal, Value = value };

    List<object?[]> Select(string table, string[] columns, ConnectorCondition where)
        => _connector.SelectAsync(new ConnectorSelectQuery
        {
            Source = new ConnectorRowSource { TableName = table, Where = where },
            Columns = columns.Select(Col).ToList(),
        }).GetAwaiter().GetResult().Rows;

    sealed record CustomerRow(string Name, decimal? CreditLimit, string? Note);

    CustomerRow? ReadCustomer(string code)
        => Select("Customer", ["CustomerName", "CreditLimit", "Note"], Eq("CustomerCode", code))
            .Select(e => new CustomerRow((string)e[0]!, (decimal?)e[1], (string?)e[2])).SingleOrDefault();

    sealed record OrderRow(decimal? Total, List<(string Product, decimal Quantity, decimal UnitPrice)> Lines, List<string> Files);

    OrderRow? ReadOrder(string orderNo)
        => Select("Order", ["Total", "Lines", "Attachments"], Eq("OrderNo", orderNo))
            .Select(e => new OrderRow(
                (decimal?)e[0],
                e[1] is string lines
                    ? JsonNode.Parse(lines)!.AsArray().Select(r => (r!["Product"]!.GetValue<string>(), r["Quantity"]!.GetValue<decimal>(), r["UnitPrice"]!.GetValue<decimal>())).ToList()
                    : new(),
                e[2] is string files ? JsonNode.Parse(files)!.AsArray().Select(f => f!["name"]!.GetValue<string>()).ToList() : new())).SingleOrDefault();

    //サンプルの顧客への一時の受注 (明細なし) を作る
    async Task InsertOrderAsync(string orderNo)
        => await _connector.InsertAsync(new ConnectorInsertCommand
        {
            TableName = "Order",
            KeyColumnNames = ["$id"],
            Values = [new ConnectorColumnValue { ColumnName = "OrderNo", Value = orderNo }, new ConnectorColumnValue { ColumnName = "CustomerCode", Value = SeedCustomerCode }],
        });

    //この実行の一時レコード (その列が LT-<実行ID> を含む) の ID
    async Task<List<decimal>> SelectIdsAsync(string table, string column)
    {
        var result = await _connector.SelectAsync(new ConnectorSelectQuery
        {
            Source = new ConnectorRowSource { TableName = table, Where = new ConnectorContainsCondition { Column = Col(column), Text = $"LT-{_run}" } },
            Columns = [Col("$id")],
        });
        return result.Rows.Select(e => Convert.ToDecimal(e[0])).ToList();
    }

    /// <summary>この実行の一時の受注と顧客を全部消す (受注が先。失敗しても例外にしない)。</summary>
    async Task CleanupAsync()
    {
        foreach (var (table, column) in new[] { ("Order", "OrderNo"), ("Customer", "CustomerCode") })
        {
            try
            {
                foreach (var id in await SelectIdsAsync(table, column))
                {
                    await _connector.DeleteAsync(new ConnectorDeleteCommand { TableName = table, Key = { new ConnectorColumnValue { ColumnName = "$id", Value = id } } });
                    TestContext.Progress.WriteLine($"後始末で一時の {table} を消した: $id={id}");
                }
            }
            catch (Exception e)
            {
                TestContext.Progress.WriteLine($"後始末に失敗 ({table}): {Redact(e.Message)}");
            }
        }
    }

    //接続先のホスト・トークンを伏せる
    string Redact(string text)
    {
        foreach (var secret in _secrets.Where(e => e.Length > 0)) text = text.Replace(secret, "***", StringComparison.OrdinalIgnoreCase);
        return text;
    }
}
