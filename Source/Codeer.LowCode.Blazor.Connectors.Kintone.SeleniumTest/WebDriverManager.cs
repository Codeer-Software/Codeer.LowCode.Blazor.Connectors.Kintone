using Codeer.LowCode.Blazor.Connectors.Kintone.SeleniumTest.Harness;
using NUnit.Framework.Interfaces;
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;

namespace Codeer.LowCode.Blazor.Connectors.Kintone.SeleniumTest
{
    /// <summary>Chrome (ヘッドレス) の起動と、画面の待ち・移動・失敗の記録の道具。</summary>
    public static class WebDriverManager
    {
        /// <summary>画面の変化を待つ上限。超えたらフリーズとみなして失敗にする。</summary>
        public static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(30);

        /// <summary>ヘッドレスの Chrome。Selenium Manager がインストール済み Chrome に合う chromedriver を自動取得する。</summary>
        public static IWebDriver CreateChrome()
        {
            var options = new ChromeOptions();
            options.AddArgument("--headless=new");
            options.AddArgument("--window-size=1600,1000");
            return new ChromeDriver(options);
        }

        /// <summary>driver で baseUrl のアプリのページ内の URL へ移動する ("/Main/Customer" のようにルート相対で渡す)。</summary>
        public static void Navigate(IWebDriver driver, string baseUrl, string relativePath)
        {
            driver.Url = baseUrl + "/" + relativePath.TrimStart('/');
            WaitLoading(driver);
        }

        /// <summary>ローディング表示 (backdrop) が無くなるまで待つ。</summary>
        public static void WaitLoading(IWebDriver driver)
            => driver.WaitUntil(() => driver.FindElements(By.ClassName("backdrop")).Count == 0);

        /// <summary>失敗したらスクリーンショット (driver) を残す。サーバーの出力は呼ぶ側が秘密を伏せてから出す。</summary>
        public static void SaveScreenshotIfFailed(IWebDriver? driver)
        {
            if (TestContext.CurrentContext.Result.Outcome.Status != TestStatus.Failed) return;
            try
            {
                if (driver is ITakesScreenshot shot)
                {
                    var dir = Path.Combine(AppContext.BaseDirectory, "TestResults");
                    Directory.CreateDirectory(dir);
                    var name = string.Join("_", TestContext.CurrentContext.Test.Name.Split(Path.GetInvalidFileNameChars()));
                    var path = Path.Combine(dir, $"{name}_{DateTime.Now:yyyyMMdd_HHmmss}.png");
                    shot.GetScreenshot().SaveAsFile(path);
                    TestContext.AddTestAttachment(path);
                }
            }
            catch (WebDriverException) { }
        }
    }
}
