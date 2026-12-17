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
    public CompanyCard(Company c, IEnumerable<PersonRow> people, WorkloadStats w)
    {
        Company = c;
        People = people.ToList();
        Workload = w;
    }

    public Company Company { get; }
    public IReadOnlyList<PersonRow> People { get; }
    public WorkloadStats Workload { get; }
    public string Name => Company.Name;
    public string Contact => string.Join("  ·  ", new[] { Company.Phone, Company.Email }.Where(s => !string.IsNullOrWhiteSpace(s)));
    public string Summary =>
        $"{People.Count} {(People.Count == 1 ? "person" : "people")} · {Workload.Open} open" +
        (Workload.Overdue > 0 ? $" · {Workload.Overdue} overdue" : "");
    public bool HasOverdue => Workload.Overdue > 0;
}

public partial class PeopleViewModel : ObservableObject
{
    private readonly MainViewModel _main;

    public PeopleViewModel(MainViewModel main) => _main = main;

    public ObservableCollection<CompanyCard> Companies { get; } = new();

    [ObservableProperty] private CompanyCard? _selectedCompany;
    [ObservableProperty] private bool _hasCompanies;

    public void Refresh()
    {
        var today = MainViewModel.Today;
        var orders = _main.AllOrders;
        var selectedId = SelectedCompany?.Company.Id;
        var cards = _main.Companies.Select(c => new CompanyCard(
                c,
                _main.AllPeople.Where(p => p.CompanyId == c.Id)
                    .OrderBy(p => p.Active ? 0 : 1).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(p => new PersonRow(p, Dashboard.Workload(orders.Where(o => o.PersonId == p.Id), today))),
                Dashboard.Workload(orders.Where(o => o.CompanyId == c.Id), today)))
            .ToList();
        MainViewModel.Reset(Companies, cards);
        HasCompanies = cards.Count > 0;
        SelectedCompany = cards.FirstOrDefault(c => c.Company.Id == selectedId) ?? cards.FirstOrDefault();
    }
}
