using Codeer.LowCode.Blazor.Connectors.Kintone.Server;
using Codeer.LowCode.Blazor.Connectors.Kintone.Test.Harness;
using System.Text.Json.Nodes;
using static Codeer.LowCode.Blazor.Connectors.Kintone.Test.Harness.Parts;

namespace Codeer.LowCode.Blazor.Connectors.Kintone.Test
{
    /// <summary>
    /// 書き込みの前の確かめ: 送るフィールドが kintone の今のフォームに同じ種類で無ければ、何も書かずにエラーにする
    /// (kintone はフォームに無いフィールドコードの値を黙って捨てて成功を返す)。
    /// </summary>
    [SetUICulture("en-US")]
    [NonParallelizable]
    public class KintoneFormCheckTest
    {
        KintoneHarness _h = null!;
        DateTime _now;

        [SetUp]
        public async Task SetUp()
        {
            _h = new KintoneHarness();
            _now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            _h.Connection.UtcNow = () => _now;
            //読み書きに使う定義を先に読ませる (このあとフォームを変えても、定義は古いまま)
            await _h.Connector.GetTableDefinitionAsync("Customer");
            await _h.Connector.GetTableDefinitionAsync("Order");
            _h.Fake.Records[TestMetadata.CustomerApp] = new() { KintoneHarness.CustomerRecord(5, "A") };
            _h.Fake.ClearRequests();
        }

        [TearDown]
        public void TearDown() => _h.Dispose();

        int FormRequests => _h.Fake.Requests.ToList().Count(e => e.IsForm);

        static void AssertNotInForm(KintoneException e, string field)
        {
            Assert.That(e.Kind, Is.EqualTo(KintoneErrorKind.NotFound));
            Assert.That(e.Message, Does.Contain($"'{field}'").And.Contain("Nothing was written"));
        }

        [Test]
        public void フォームから無くなったフィールドへの更新は書かずにエラー()
        {
            _h.Fake.Forms[TestMetadata.CustomerApp].Remove("Note");
            var e = Assert.ThrowsAsync<KintoneException>(() => _h.Connector.UpdateAsync(Update("Customer", ("$id", 5m), ("Name", "B"), ("Note", "x"))))!;
            AssertNotInForm(e, "Note");
            Assert.That(_h.Fake.WriteRequests, Is.Empty);
        }

        [Test]
        public void フォームから無くなったフィールドを含む作成は書かずにエラー()
        {
            _h.Fake.Forms[TestMetadata.CustomerApp].Remove("Note");
            var e = Assert.ThrowsAsync<KintoneException>(() => _h.Connector.InsertAsync(Insert("Customer", "$id", ("Code", "C9"), ("Note", "x"))))!;
            AssertNotInForm(e, "Note");
            Assert.That(_h.Fake.WriteRequests, Is.Empty);
        }

        [Test]
        public async Task 無くなったフィールドを送らない書き込みは通る()
        {
            _h.Fake.Forms[TestMetadata.CustomerApp].Remove("Note");
            Assert.That((await _h.Connector.UpdateAsync(Update("Customer", ("$id", 5m), ("Name", "B")))).IsUpdated, Is.True);
            //作成は値が null の列を送らない
            await _h.Connector.InsertAsync(Insert("Customer", "$id", ("Code", "C9"), ("Note", null)));
            Assert.That(_h.Fake.WriteRequests, Has.Count.EqualTo(2));
        }

        [Test]
        public void 種類の変わったフィールドへの更新は書かずにエラー()
        {
            _h.Fake.Forms[TestMetadata.CustomerApp]["Name"]!["type"] = "NUMBER";
            var e = Assert.ThrowsAsync<KintoneException>(() => _h.Connector.UpdateAsync(Update("Customer", ("$id", 5m), ("Name", "123"))))!;
            AssertNotInForm(e, "Name");
            Assert.That(_h.Fake.WriteRequests, Is.Empty);
        }

        [Test]
        public void テーブルの中の無くなったフィールドを送る書き込みは書かずにエラー()
        {
            _h.Fake.Forms[TestMetadata.OrderApp]["Lines"]!["fields"]!.AsObject().Remove("Qty");
            var lines = new JsonArray { new JsonObject { ["Product"] = "P", ["Qty"] = 2 } }.ToJsonString();
            var e = Assert.ThrowsAsync<KintoneException>(() => _h.Connector.InsertAsync(Insert("Order", "$id", ("Lines", lines))))!;
            AssertNotInForm(e, "Lines.Qty");
            Assert.That(_h.Fake.WriteRequests, Is.Empty);
        }

        [Test]
        public async Task テーブルの中の無くなったフィールドを送らない行は通る()
        {
            _h.Fake.Forms[TestMetadata.OrderApp]["Lines"]!["fields"]!.AsObject().Remove("Qty");
            var lines = new JsonArray { new JsonObject { ["Product"] = "P" } }.ToJsonString();
            await _h.Connector.InsertAsync(Insert("Order", "$id", ("Lines", lines)));
            Assert.That(_h.Fake.WriteRequests, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task 今のフォームは一定時間持ち書き込みのたびには読まない()
        {
            await _h.Connector.UpdateAsync(Update("Customer", ("$id", 5m), ("Name", "B")));
            await _h.Connector.UpdateAsync(Update("Customer", ("$id", 5m), ("Name", "C")));
            await _h.Connector.InsertAsync(Insert("Customer", "$id", ("Code", "C9")));
            Assert.That(FormRequests, Is.EqualTo(1));

            _now += KintoneConnection.CurrentFormLifetime;
            await _h.Connector.UpdateAsync(Update("Customer", ("$id", 5m), ("Name", "D")));
            Assert.That(FormRequests, Is.EqualTo(2));
        }

        [Test]
        public async Task 持っているフォームと合わなければ読み直してから決める()
        {
            //Note の無いフォームを持たせる
            var note = _h.Fake.Forms[TestMetadata.CustomerApp]["Note"]!.DeepClone();
            _h.Fake.Forms[TestMetadata.CustomerApp].Remove("Note");
            await _h.Connector.UpdateAsync(Update("Customer", ("$id", 5m), ("Name", "B")));
            Assert.That(FormRequests, Is.EqualTo(1));

            //フォームに Note が戻った (持っているフォームが古いだけ) → 読み直して通る
            _h.Fake.Forms[TestMetadata.CustomerApp]["Note"] = note;
            Assert.That((await _h.Connector.UpdateAsync(Update("Customer", ("$id", 5m), ("Note", "x")))).IsUpdated, Is.True);
            Assert.That(FormRequests, Is.EqualTo(2));
        }

        [Test]
        public void フォームを読めなければ書かない()
        {
            _h.Fake.Override(e => e.IsForm, _ => FakeKintone.Error(System.Net.HttpStatusCode.Forbidden, "GAIA_NO01", "no permission"));
            Assert.ThrowsAsync<KintoneException>(() => _h.Connector.UpdateAsync(Update("Customer", ("$id", 5m), ("Name", "B"))));
            Assert.That(_h.Fake.WriteRequests, Is.Empty);
        }

        [Test]
        public async Task 書くフィールドが無ければフォームを読まない()
        {
            //Id の列を同じ値で書くだけ (送る項目なし)
            await _h.Connector.UpdateAsync(Update("Customer", ("$id", 5m)));
            Assert.That(FormRequests, Is.EqualTo(0));
        }
    }
}
