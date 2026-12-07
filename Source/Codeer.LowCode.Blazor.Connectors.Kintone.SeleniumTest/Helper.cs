using Codeer.LowCode.Blazor.SeleniumDrivers;
using OpenQA.Selenium;
using OpenQA.Selenium.Interactions;
using OpenQA.Selenium.Support.UI;

namespace Codeer.LowCode.Blazor.Connectors.Kintone.SeleniumTest;

public static class Helper
{
    public static void DoubleClick(this IWebElement element)
    {
        var driver = (element as IWrapsDriver)?.WrappedDriver;
        if (driver is IJavaScriptExecutor js)
        {
            js.ExecuteScript("arguments[0].scrollIntoView({block:'center', inline:'center'});", element);
        }
        new Actions(driver).MoveToElement(element).DoubleClick(element).Perform();
    }

    /// <summary>MessageBox (確認ダイアログ) のボタンを押して、閉じるまで待つ。0 = 左端 (OK / はい)。</summary>
    public static void ClickMessageBoxButton(this IWebDriver driver, int index = 0)
    {
        driver.AttachMessageBox().Buttons.GetItem(index).Click();
        driver.WaitUntil(() => driver.FindElements(By.CssSelector(".modal.show[data-system='message-box']")).Count == 0);
        WebDriverManager.WaitLoading(driver);
    }

    /// <summary>
    /// action (保存のボタンを押すなど) のあとに出た失敗の表示 (MessageBox かエラーのトースト) を待ち、その文を返す。MessageBox なら閉じる。
    /// 前のテストのトーストが消え切っていなくても読まないよう、action の前からあったトーストは見ない。
    /// </summary>
    public static string WaitErrorMessage(this IWebDriver driver, Action action)
    {
        const string toastSelector = ".toast-error .toast-message, .toast-warning .toast-message";
        var before = driver.FindElements(By.CssSelector(toastSelector)).ToHashSet();
        action();
        var found = driver.WaitUntil(() =>
        {
            var box = driver.FindElements(By.CssSelector(".modal.show[data-system='message-box']")).FirstOrDefault();
            if (box != null && box.Text.Length > 0) return Tuple.Create(box.Text, true);
            var toasts = string.Join("\n", driver.FindElements(By.CssSelector(toastSelector)).Where(e => !before.Contains(e)).Select(e => e.Text).Where(e => e.Length > 0));
            return toasts.Length > 0 ? Tuple.Create(toasts, false) : null;
        })!;
        if (found.Item2) driver.ClickMessageBoxButton(0);
        return found.Item1;
    }

    /// <summary>
    /// action (保存のボタンを押すなど) のあと、saved が成り立つか失敗の表示 (MessageBox かエラーのトースト) が出るまで待つ。
    /// 成り立てば null、失敗の表示が出ればその文を返す (MessageBox なら閉じる・トーストは閉じるボタンを押す)。action の前からあったトーストは見ない。
    /// </summary>
    public static string? WaitSavedOrError(this IWebDriver driver, Action action, Func<bool> saved)
    {
        const string toastSelector = ".toast-error .toast-message, .toast-warning .toast-message";
        var before = driver.FindElements(By.CssSelector(toastSelector)).ToHashSet();
        action();
        var found = driver.WaitUntil(() =>
        {
            if (saved()) return Tuple.Create(string.Empty, false);
            var box = driver.FindElements(By.CssSelector(".modal.show[data-system='message-box']")).FirstOrDefault();
            if (box != null && box.Text.Length > 0) return Tuple.Create(box.Text, true);
            var toasts = string.Join("\n", driver.FindElements(By.CssSelector(toastSelector)).Where(e => !before.Contains(e)).Select(e => e.Text).Where(e => e.Length > 0));
            return toasts.Length > 0 ? Tuple.Create(toasts, false) : null;
        })!;
        if (found.Item1.Length == 0) return null;
        if (found.Item2) driver.ClickMessageBoxButton(0);
        else driver.CloseErrorToasts();
        return found.Item1;
    }

    /// <summary>ブラウザのログインのまま GET して、状態と本文 (文字) を返す。</summary>
    public static (long Status, string Body) Fetch(this IWebDriver driver, string url)
    {
        var result = (IReadOnlyCollection<object>)((IJavaScriptExecutor)driver).ExecuteAsyncScript(
            "const done = arguments[arguments.length - 1]; fetch(arguments[0]).then(r => r.text().then(t => done([r.status, t]))).catch(e => done([0, String(e)]));", url);
        var values = result.ToList();
        return ((long)values[0], (string)values[1]);
    }

    /// <summary>ブラウザのログインのまま GET して、本文のバイト列を返す (成功しなければ失敗にする)。</summary>
    public static byte[] FetchBytes(this IWebDriver driver, string url)
    {
        var result = (IReadOnlyCollection<object>)((IJavaScriptExecutor)driver).ExecuteAsyncScript(
            "const done = arguments[arguments.length - 1]; fetch(arguments[0]).then(r => r.arrayBuffer().then(b => { let s = ''; for (const x of new Uint8Array(b)) s += String.fromCharCode(x); done([r.status, btoa(s)]); })).catch(e => done([0, '']));", url);
        var values = result.ToList();
        Assert.That((long)values[0], Is.EqualTo(200L), url);
        return Convert.FromBase64String((string)values[1]);
    }

    /// <summary>エラーのトーストの閉じるボタンを押す (消え切るのは待たない)。</summary>
    public static void CloseErrorToasts(this IWebDriver driver)
    {
        foreach (var button in driver.FindElements(By.CssSelector(".toast-error .toast-close-button, .toast-warning .toast-close-button")))
        {
            try { ((IJavaScriptExecutor)driver).ExecuteScript("arguments[0].click();", button); }
            catch (StaleElementReferenceException) { }
        }
    }

    /// <summary>
    /// 条件が成り立つ (true / null 以外を返す) まで待つ。描き直しの途中で要素が差し替わったときは、もう一度見る。
    /// <see cref="WebDriverManager.WaitTimeout"/> を超えたら失敗にする。
    /// </summary>
    public static T WaitUntil<T>(this IWebDriver driver, Func<T> condition)
    {
        var wait = new WebDriverWait(driver, WebDriverManager.WaitTimeout);
        wait.IgnoreExceptionTypes(typeof(NoSuchElementException), typeof(StaleElementReferenceException));
        return wait.Until(_ => condition());
    }
}
