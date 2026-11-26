using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using Trip.Core;

namespace Trip.App.ViewModels;

public sealed class ProjectLink(string id, string name, bool active, bool missing) : ObservableObject
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public bool Missing { get; } = missing;
    bool selected = active;
    public bool Active { get => selected; set => SetProperty(ref selected, value); }
}
public sealed class FolderGroup : ObservableObject
{
    public string? Id { get; init; }
    public string Name { get; init; } = "";
    public ObservableCollection<ProjectLink> Projects { get; } = [];
    bool expanded = true; public Action<bool>? Changed { get; init; }
    public bool Expanded { get => expanded; set { if (SetProperty(ref expanded, value)) Changed?.Invoke(value); } }
}
public sealed class DayLink(string id, string date, string city, string label) : ObservableObject
{
    string dayId = id, dayDate = date, dayCity = city, dayLabel = label;
    public string Id => dayId;
    public string Date => dayDate;
    public string City => dayCity;
    public string Label => dayLabel;
    public void Update(DayLink next)
    {
        SetProperty(ref dayId, next.Id, nameof(Id));
        SetProperty(ref dayDate, next.Date, nameof(Date));
        SetProperty(ref dayCity, next.City, nameof(City));
        SetProperty(ref dayLabel, next.Label, nameof(Label));
    }
    bool active; public bool Active { get => active; set => SetProperty(ref active, value); }
}
public sealed class CheckRow : ObservableObject
{
    public string Text { get; private set; } = ""; bool done; public Action<bool>? Change { get; set; }
    public CheckRow(string text = "") { Text = text; }
    public void Synchronize(CheckRow next) { if (Text != next.Text) { Text = next.Text; OnPropertyChanged(nameof(Text)); } if (done != next.done) { done = next.done; OnPropertyChanged(nameof(Done)); } Change = next.Change; }
    public bool Done { get => done; set { if (SetProperty(ref done, value)) Change?.Invoke(value); } }
}
public sealed class ItemRow : ObservableObject
{
    public string Id { get; set; } = ""; public string Title { get; set; } = ""; public string Type { get; set; } = ""; public string Kind { get; set; } = ""; public string Time { get; set; } = ""; public string Details { get; set; } = ""; public string Booking { get; set; } = "";
    public string ContentKey { get; set; } = "";
    public bool IsTransport => Kind == "transport";
    public List<ModuleFact> Facts { get; set; } = [];
    public List<TransportRow> Legs { get; set; } = [];
    bool canUp; public bool CanUp { get => canUp; set => SetProperty(ref canUp, value); }
    bool canDown; public bool CanDown { get => canDown; set => SetProperty(ref canDown, value); }
    public ObservableCollection<CheckRow> Checks { get; } = [];
    public void Update(ItemRow next)
    {
        void Notify(string name, bool changed) { if (changed) OnPropertyChanged(name); }
        bool title = Title != next.Title, type = Type != next.Type, kind = Kind != next.Kind, time = Time != next.Time, details = Details != next.Details, booking = Booking != next.Booking;
        Title = next.Title; Type = next.Type; Kind = next.Kind; Time = next.Time; Details = next.Details; Booking = next.Booking; ContentKey = next.ContentKey;
        if (!Facts.SequenceEqual(next.Facts)) { Facts = next.Facts; OnPropertyChanged(nameof(Facts)); }
        if (!Legs.SequenceEqual(next.Legs)) { Legs = next.Legs; OnPropertyChanged(nameof(Legs)); }
        CanUp = next.CanUp; CanDown = next.CanDown;
        for (int i = 0; i < next.Checks.Count; i++) { if (i < Checks.Count) Checks[i].Synchronize(next.Checks[i]); else Checks.Add(next.Checks[i]); }
        while (Checks.Count > next.Checks.Count) Checks.RemoveAt(Checks.Count - 1);
        Notify(nameof(Title), title); Notify(nameof(Type), type); Notify(nameof(Kind), kind); Notify(nameof(IsTransport), kind); Notify(nameof(Time), time); Notify(nameof(Details), details); Notify(nameof(Booking), booking);
    }
}
public record BookingRow(string Id, string DayId, string Date, string Type, string Name, string Status, string Details = "")
{
    public bool HasDetails => Details != "";
}
public record BudgetGroup(string Label, decimal? Total, string Original, string Color)
{
    public string MixedCurrencies => Original.Contains('\n') ? Original : "";
    public string Renminbi => Total.HasValue ? $"RMB {Total:N2}" : "汇率待填写";
}

public record ModuleFact(string Label, string Text);
public record TransportRow(string Number, string Route, string Information, string Time, string Amount = "", bool HasSeparator = false) { public bool HasAmount => Amount != ""; }
public static class ModulePresentation
{
    public static List<ModuleFact> Facts(JsonObject p, JsonObject b)
    {
        var facts = new List<ModuleFact>();
        if (b.S("type") == "stay") facts.Add(new("行动", b.S("action")));
        else if (b.S("location") != "") facts.Add(new("地点", b.S("location")));
        if (b["cost"] is JsonObject c) facts.Add(new("金额", $"{c.S("currency")} {c.N("amount"):N2}" + (c.S("basis") == "person" ? $" / 人 × {c.I("count")}  ·  合计 {Planner.Planned(b):N2}" : "  ·  合计")));
        if (b.S("notes") != "") facts.Add(new("备注", b.S("notes")));
        return facts;
    }
    public static List<TransportRow> Legs(JsonObject p, JsonObject b)
    {
        if (b.S("type") != "transport") return [];
        return b.A("legs").Objects().Select((l, i) =>
        {
            var t = l.O("timing"); string time = "";
            if (t.S("mode") == "duration") time = "时长 " + Planner.Duration(t.I("minutes"));
            else if (t.S("mode") == "period") time = t.S("label");
            else if (t.S("mode") == "time")
            {
                string Point(JsonObject point) => p.A("days").Objects().First(d => d.S("id") == point.S("dayId")).S("date")[5..] + " " + point.S("time");
                time = Point(l.O("departure")) + " → " + Point(l.O("arrival"));
                var start = Contract.PointUtc(p, l.O("departure")); var end = Contract.PointUtc(p, l.O("arrival"));
                if (start != null && end != null) { var span = (end - start)!.Value; time += "  ·  " + Planner.Duration((int)span.TotalMinutes); }
            }
            return new TransportRow(b["multiLeg"]?.GetValue<bool>() == true || b.A("legs").Count > 1 ? $"第 {i + 1} 程" : "交通信息", l.S("from") + " → " + l.S("to"), string.Join(" · ", new[] { l.S("mode"), l.S("service"), l.S("seat") }.Where(x => x != "")), time, l["cost"] is JsonObject fare ? "金额：" + Planner.CostText(fare) : "", i > 0);
        }).ToList();
    }
}

public record BudgetDetail(string Date, string Name, string Renminbi, string Original);
public record BudgetCategory(string Label, List<BudgetDetail> Items);
