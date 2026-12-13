using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Trip.Core;

public static class BudgetWorkbook
{
    static readonly XNamespace Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    static readonly XNamespace DocRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
    static readonly XNamespace Types = "http://schemas.openxmlformats.org/package/2006/content-types";

    public static void Save(string path, JsonObject project)
    {
        var temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, Guid.NewGuid() + ".tmp");
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                void Part(string name, XElement xml)
                {
                    using var output = zip.CreateEntry(name).Open();
                    xml.Save(output, SaveOptions.DisableFormatting);
                }
                XElement Relationship(string type, string target) => new(Rel + "Relationships",
                    new XElement(Rel + "Relationship", new XAttribute("Id", "rId1"), new XAttribute("Type", DocRel.NamespaceName + "/" + type), new XAttribute("Target", target)));
                XElement Type(string tag, string attr, string key, string mime) => new(Types + tag, new XAttribute(attr, key), new XAttribute("ContentType", mime));
                const string mime = "application/vnd.openxmlformats-officedocument.spreadsheetml.";
                Part("[Content_Types].xml", new XElement(Types + "Types",
                    Type("Default", "Extension", "rels", "application/vnd.openxmlformats-package.relationships+xml"),
                    Type("Override", "PartName", "/xl/workbook.xml", mime + "sheet.main+xml"),
                    Type("Override", "PartName", "/xl/worksheets/sheet1.xml", mime + "worksheet+xml")));
                Part("_rels/.rels", Relationship("officeDocument", "xl/workbook.xml"));
                Part("xl/_rels/workbook.xml.rels", Relationship("worksheet", "worksheets/sheet1.xml"));
                Part("xl/workbook.xml", new XElement(Sheet + "workbook", new XElement(Sheet + "sheets",
                    new XElement(Sheet + "sheet", new XAttribute("name", "预算明细"), new XAttribute("sheetId", 1), new XAttribute(DocRel + "id", "rId1")))));

                var data = new XElement(Sheet + "sheetData");
                int index = 0;
                void Row(params object[] fields)
                {
                    index++;
                    data.Add(new XElement(Sheet + "row", new XAttribute("r", index), fields.Select((value, column) =>
                        new XElement(Sheet + "c", new XAttribute("r", $"{(char)('A' + column)}{index}"),
                            value is decimal amount ? new XElement(Sheet + "v", amount) :
                            new object[] { new XAttribute("t", "inlineStr"), new XElement(Sheet + "is", new XElement(Sheet + "t", value)) }))));
                }
                bool multiPeople = project.Features().B("multiPeople");
                void CostRow(object people, params object[] fields) =>
                    Row(multiPeople ? [.. fields, people] : fields);

                bool multi = project.Features().B("multiCurrency");
                string currency = project.Money().S("currency");
                if (multi) CostRow("计价人数", "日期", "类别", "事项", "币种", "原币金额", "折合人民币");
                else CostRow("计价人数", "日期", "类别", "事项", $"金额（{currency}）");
                var rows = Planner.Rows(project);
                decimal? total = 0;
                decimal? Rate(string code) => code == "CNY" ? 1m : project.Money().O("rates")[code]?.GetValue<decimal>();
                foreach (var row in rows)
                {
                    object people = row.People.HasValue ? (decimal)row.People.Value : "";
                    if (multi)
                        CostRow(people, row.Date, row.Category, row.Name, row.Currency, row.Amount, (object?)Planner.Sum(project, [row]).Total ?? "汇率待填写");
                    else
                    {
                        decimal? amount = row.Amount;
                        if (row.Currency != currency && row.Amount != 0)
                            amount = row.Amount * Rate(row.Currency) / Rate(currency);
                        if (amount.HasValue) amount = Planner.Round(amount.Value);
                        total += amount;
                        CostRow(people, row.Date, row.Category, row.Name, (object?)amount ?? "汇率待填写");
                    }
                }
                int lastDetail = index;
                if (multi) CostRow("", "", "", "合计人民币", "", "", (object?)Planner.Sum(project, rows).Total ?? "汇率待填写");
                else CostRow("", "", "", "合计", (object?)total ?? "汇率待填写");
                int[] widths = multi ? [14, 14, 48, 10, 18, 18] : [14, 14, 48, 20];
                if (multiPeople) widths = [.. widths, 12];
                char lastColumn = (char)('A' + widths.Length - 1);
                Part("xl/worksheets/sheet1.xml", new XElement(Sheet + "worksheet",
                    new XElement(Sheet + "cols", widths.Select((w,i) => new XElement(Sheet + "col",
                        new XAttribute("min", i+1), new XAttribute("max", i+1), new XAttribute("width", w), new XAttribute("customWidth", 1)))),
                    data, new XElement(Sheet + "autoFilter", new XAttribute("ref", $"A1:{lastColumn}{lastDetail}"))));
            }
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}
