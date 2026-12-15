namespace Fm.Core;

public enum WorkOrderType { Fault = 0, Preventive = 1, Other = 2 }
public enum Priority { Low = 0, Medium = 1, High = 2, Urgent = 3 }
public enum WorkOrderStatus { Reported = 0, InProgress = 1, Waiting = 2, Done = 3 }

/// <summary>Radni nalog / prijava kvara.</summary>
public class WorkOrder
{
    public long Id { get; set; }
    public int Number { get; set; }
    public string Title { get; set; } = "";
    public WorkOrderType Type { get; set; } = WorkOrderType.Fault;
    public Priority Priority { get; set; } = Priority.Medium;
    public WorkOrderStatus Status { get; set; } = WorkOrderStatus.Reported;
    public string? Location { get; set; }
    public string? Equipment { get; set; }
    public string? Description { get; set; }
    public string? Assignee { get; set; }
    public string? Note { get; set; }
    public DateTime? DueDate { get; set; }
    public decimal? Cost { get; set; }
    /// <summary>Datum kreiranja; za nov nalog ga postavlja <see cref="ProjectDatabase.SaveWorkOrder"/>.</summary>
    public DateTime CreatedAt { get; set; }
    public DateTime? CompletedAt { get; set; }

    /// <summary>IFC GlobalId elementa iz modela (ostaje isti pri novom eksportu iz Revita).</summary>
    public string? ElementGuid { get; set; }
    public string? ElementName { get; set; }

    public bool IsOpen => Status != WorkOrderStatus.Done;
    public bool IsOverdue(DateTime today) => IsOpen && DueDate is { } d && d.Date < today.Date;

    public WorkOrder Clone() => (WorkOrder)MemberwiseClone();
}

/// <summary>Plan preventivnog održavanja koji se ponavlja na svakih N dana.</summary>
public class MaintenancePlan
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string? Location { get; set; }
    public string? Equipment { get; set; }
    public int IntervalDays { get; set; } = 30;
    public DateTime? LastDone { get; set; }
    public string? Note { get; set; }
    public string? ElementGuid { get; set; }
    public string? ElementName { get; set; }

    /// <summary>Sledeći rok. Plan koji nikad nije izvršen dospeva odmah.</summary>
    public DateTime NextDue(DateTime today) => LastDone is { } d ? d.Date.AddDays(IntervalDays) : today.Date;
    public int DaysUntilDue(DateTime today) => (NextDue(today) - today.Date).Days;

    public MaintenancePlan Clone() => (MaintenancePlan)MemberwiseClone();
}

/// <summary>Nazivi za prikaz u korisničkom interfejsu.</summary>
public static class Labels
{
    public static string Of(WorkOrderType t) => t switch
    {
        WorkOrderType.Fault => "Kvar",
        WorkOrderType.Preventive => "Preventiva",
        _ => "Ostalo",
    };

    public static string Of(Priority p) => p switch
    {
        Priority.Low => "Nizak",
        Priority.Medium => "Srednji",
        Priority.High => "Visok",
        _ => "Hitan",
    };

    public static string Of(WorkOrderStatus s) => s switch
    {
        WorkOrderStatus.Reported => "Prijavljeno",
        WorkOrderStatus.InProgress => "U toku",
        WorkOrderStatus.Waiting => "Čeka deo / izvođača",
        _ => "Završeno",
    };
}
