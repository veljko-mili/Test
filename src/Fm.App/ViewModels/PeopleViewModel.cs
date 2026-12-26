using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Fm.Core;

namespace Fm.App.ViewModels;

/// <summary>A person on a company card, with their workload.</summary>
public sealed class PersonRow
{
    public PersonRow(Person p, WorkloadStats w)
    {
        Person = p;
        Workload = w;
    }

    public Person Person { get; }
    public WorkloadStats Workload { get; }
    public string Name => Person.Name;
    public string Initials => Look.Initials(Name);
    public string? Role => Person.Role;
    public string? Phone => Person.Phone;
    public string? Email => Person.Email;
    public bool Active => Person.Active;
    public string StatusText => Person.Active ? "" : "inactive";
    public int Open => Workload.Open;
    public int Overdue => Workload.Overdue;
    public int DoneThisMonth => Workload.DoneThisMonth;
}

/// <summary>A company card: contact details, people and workload.</summary>
public sealed class CompanyCard
{
    public CompanyCard(Company c, IEnumerable<PersonRow> people, WorkloadStats w, IReadOnlyList<WorkOrderRow> openOrders)
    {
        OpenOrders = openOrders;
        Company = c;
        People = people.ToList();
        Workload = w;
    }

    public Company Company { get; }
    public IReadOnlyList<PersonRow> People { get; }
    public WorkloadStats Workload { get; }
    public string Name => Company.Name;
    public string Initials => Look.Initials(Name);
    /// <summary>The company's open orders, the late ones first.</summary>
    public IReadOnlyList<WorkOrderRow> OpenOrders { get; }
    /// <summary>"+44 20 5550 1420 · 3 people"</summary>
    public string Summary => string.Join(" · ", new[] { Company.Phone, Look.Count(People.Count, "person", "people") }.Where(s => !string.IsNullOrWhiteSpace(s)));
    public string OpenText => $"{Workload.Open} open";
    public string OverdueText => Workload.Overdue > 0 ? $"{Workload.Overdue} overdue" : "";
    public bool HasOverdue => Workload.Overdue > 0;
}

public partial class PeopleViewModel : ObservableObject
{
    private readonly MainViewModel _main;

    public PeopleViewModel(MainViewModel main) => _main = main;

    public ObservableCollection<CompanyCard> Companies { get; } = new();

    [ObservableProperty] private CompanyCard? _selectedCompany;
    [ObservableProperty] private bool _hasCompanies;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private bool _nothingFound;

    partial void OnSearchChanged(string value) => Refresh();

    private bool Matches(Company c)
    {
        var q = Search.Trim();
        return q.Length == 0 || new[] { c.Name, c.Phone, c.Email, c.Address, c.Note }
            .Concat(_main.AllPeople.Where(p => p.CompanyId == c.Id).SelectMany(p => new[] { p.Name, p.Role, p.Phone, p.Email }))
            .Any(t => t?.Contains(q, StringComparison.CurrentCultureIgnoreCase) == true);
    }

    public void Refresh()
    {
        var today = MainViewModel.Today;
        var orders = _main.AllOrders;
        var selectedId = SelectedCompany?.Company.Id;
        var cards = _main.Companies.Where(Matches).Select(c => new CompanyCard(
                c,
                _main.AllPeople.Where(p => p.CompanyId == c.Id)
                    .OrderBy(p => p.Active ? 0 : 1).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(p => new PersonRow(p, Dashboard.Workload(orders.Where(o => o.PersonId == p.Id), today))),
                Dashboard.Workload(orders.Where(o => o.CompanyId == c.Id), today),
                Dashboard.Sort(orders.Where(o => o.IsOpen && o.CompanyId == c.Id), today).Select(_main.Row).ToList()))
            .ToList();
        MainViewModel.Reset(Companies, cards);
        HasCompanies = _main.Companies.Count > 0;
        NothingFound = HasCompanies && cards.Count == 0;
        SelectedCompany = cards.FirstOrDefault(c => c.Company.Id == selectedId) ?? cards.FirstOrDefault();
    }
}
