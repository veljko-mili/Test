namespace Fm.Core;

public enum WorkOrderType { Fault = 0, Preventive = 1, Other = 2 }
public enum Priority { Low = 0, Medium = 1, High = 2, Urgent = 3 }
public enum WorkOrderStatus { Reported = 0, InProgress = 1, Waiting = 2, Done = 3 }
public enum RepeatUnit { None = 0, Days = 1, Weeks = 2, Months = 3 }

/// <summary>How often a work order repeats. Months are calendar months (31 Jan + 1 month = 28/29 Feb).</summary>
public readonly record struct Recurrence(RepeatUnit Unit, int Every)
{
    public static Recurrence None => new(RepeatUnit.None, 0);
    public static Recurrence Weekly => new(RepeatUnit.Weeks, 1);
    public static Recurrence Monthly => new(RepeatUnit.Months, 1);
    public static Recurrence Quarterly => new(RepeatUnit.Months, 3);
    public static Recurrence HalfYearly => new(RepeatUnit.Months, 6);
    public static Recurrence Yearly => new(RepeatUnit.Months, 12);

    /// <summary>The common choices offered in the order form (custom values are possible too).</summary>
    public static IReadOnlyList<Recurrence> Presets { get; } = new[] { None, Weekly, Monthly, Quarterly, HalfYearly, Yearly };

    public bool IsSet => Unit != RepeatUnit.None && Every > 0;

    /// <summary>The date one period after <paramref name="from"/>.</summary>
    public DateTime After(DateTime from) => Unit switch
    {
        RepeatUnit.Days => from.Date.AddDays(Every),
        RepeatUnit.Weeks => from.Date.AddDays(7 * Every),
        RepeatUnit.Months => from.Date.AddMonths(Every),
        _ => from.Date,
    };

    /// <summary>Converts an old "every N days" interval into the closest natural recurrence.</summary>
    public static Recurrence FromDays(int days) => days switch
    {
        <= 0 => None,
        7 => Weekly,
        14 => new(RepeatUnit.Weeks, 2),
        30 or 31 => Monthly,
        60 or 61 or 62 => new(RepeatUnit.Months, 2),
        90 or 91 or 92 => Quarterly,
        180 or 181 or 182 or 183 => HalfYearly,
        365 or 366 => Yearly,
        730 or 731 => new(RepeatUnit.Months, 24),
        _ => new(RepeatUnit.Days, days),
    };

    public override string ToString()
    {
        if (!IsSet) return "Does not repeat";
        if (this == Weekly) return "Weekly";
        if (this == Monthly) return "Monthly";
        if (this == Yearly) return "Yearly";
        if (Unit == RepeatUnit.Months && Every % 12 == 0) return $"Every {Every / 12} years";
        var unit = Unit switch { RepeatUnit.Days => "days", RepeatUnit.Weeks => "weeks", _ => "months" };
        return Every == 1 ? $"Every {unit.TrimEnd('s')}" : $"Every {Every} {unit}";
    }
}

/// <summary>A model element linked to a work order.</summary>
public sealed class OrderElement
{
    /// <summary>IFC GlobalId (stays the same when Revit re-exports the model).</summary>
    public string Guid { get; set; } = "";
    public string? Name { get; set; }
    /// <summary>Value of the FM code parameter (e.g. Mark), used to find the element again if its GlobalId changes.</summary>
    public string? FmCode { get; set; }
    /// <summary>In a work order: the day the work on this element was done; null while it is to do.</summary>
    public DateTime? DoneAt { get; set; }
    /// <summary>In a work order: the level and room of the element (from the model).</summary>
    public string? Level { get; set; }
    public string? Room { get; set; }

    public OrderElement Clone() => (OrderElement)MemberwiseClone();
}

/// <summary>A group of model elements with a name, kept in the project (as a selection set in Navisworks).</summary>
public sealed class SelectionSet
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public List<OrderElement> Elements { get; set; } = new();
}

/// <summary>A name you gave to a room; the model itself is not changed.</summary>
public sealed class RoomName
{
    /// <summary>IFC GlobalId of the room.</summary>
    public string Guid { get; set; } = "";
    /// <summary>The room's number and level, to find it again when its GlobalId changes with a new export.</summary>
    public string? Number { get; set; }
    public string? Level { get; set; }
    public string Name { get; set; } = "";
}

/// <summary>
/// Where the work is: a point in the model (metres, the coordinates of the IFC files), with its level and room.
/// An order can have a place without any element (e.g. a stain on a ceiling).
/// </summary>
public sealed record OrderPlace(double X, double Y, double Z, string? Level, string? Room)
{
    /// <summary>"Entrance · Ground floor"</summary>
    public string Text => string.Join(" · ", new[] { Room, Level }.Where(t => !string.IsNullOrWhiteSpace(t))) is { Length: > 0 } t ? t : "A place in the model";
}

/// <summary>A work order: a fault report, a preventive task or other work.</summary>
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
    public string? Note { get; set; }
    public DateTime? DueDate { get; set; }
    public decimal? Cost { get; set; }
    /// <summary>The cost's currency; null = the project's main currency.</summary>
    public string? Currency { get; set; }
    /// <summary>Creation date; set by <see cref="ProjectDatabase.SaveWorkOrder"/> for a new order.</summary>
    public DateTime CreatedAt { get; set; }
    public DateTime? CompletedAt { get; set; }

    public RepeatUnit RepeatUnit { get; set; }
    public int RepeatEvery { get; set; }
    /// <summary>The order created automatically when this recurring order was completed.</summary>
    public long? NextOrderId { get; set; }

    public long? CompanyId { get; set; }
    public long? PersonId { get; set; }
    /// <summary>Filled when reading from the database (not saved).</summary>
    public string? CompanyName { get; set; }
    /// <summary>Filled when reading from the database (not saved).</summary>
    public string? PersonName { get; set; }

    public List<OrderElement> Elements { get; set; } = new();

    // How the place is stored (see Place)
    public double? PlaceX { get; set; }
    public double? PlaceY { get; set; }
    public double? PlaceZ { get; set; }
    public string? PlaceLevel { get; set; }
    public string? PlaceRoom { get; set; }

    /// <summary>The place of the work on the floor plan and in 3D; null when none was chosen.</summary>
    public OrderPlace? Place
    {
        get => PlaceX is { } x && PlaceY is { } y && PlaceZ is { } z ? new OrderPlace(x, y, z, PlaceLevel, PlaceRoom) : null;
        set => (PlaceX, PlaceY, PlaceZ, PlaceLevel, PlaceRoom) = (value?.X, value?.Y, value?.Z, value?.Level, value?.Room);
    }

    /// <summary>Attached documents to save with the order; null = leave the attachments as they are.</summary>
    public List<long>? DocumentIds { get; set; }

    public Recurrence Recurrence
    {
        get => new(RepeatUnit, RepeatEvery);
        set { RepeatUnit = value.IsSet ? value.Unit : RepeatUnit.None; RepeatEvery = value.IsSet ? value.Every : 0; }
    }

    public bool IsOpen => Status != WorkOrderStatus.Done;
    public bool IsOverdue(DateTime today) => IsOpen && DueDate is { } d && d.Date < today.Date;
    public int DoneElements => Elements.Count(e => e.DoneAt is not null);
    public bool IsLinkedTo(string guid) => Elements.Any(e => e.Guid == guid);

    /// <summary>"Person (Company)", or whichever of the two is set.</summary>
    public string? AssigneeText =>
        PersonName is null ? CompanyName : CompanyName is null ? PersonName : $"{PersonName} ({CompanyName})";

    public WorkOrder Clone()
    {
        var c = (WorkOrder)MemberwiseClone();
        c.Elements = Elements.Select(e => e.Clone()).ToList();
        c.DocumentIds = DocumentIds?.ToList();
        return c;
    }
}

/// <summary>A company (own maintenance team, contractor, service provider) that orders are assigned to.</summary>
public sealed class Company
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Address { get; set; }
    public string? Note { get; set; }

    public Company Clone() => (Company)MemberwiseClone();
    public override string ToString() => Name;
}

/// <summary>A responsible person who belongs to a company.</summary>
public sealed class Person
{
    public long Id { get; set; }
    public long CompanyId { get; set; }
    public string Name { get; set; } = "";
    public string? Role { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Note { get; set; }
    public bool Active { get; set; } = true;

    public Person Clone() => (Person)MemberwiseClone();
    public override string ToString() => Name;
}

/// <summary>Display names for the user interface.</summary>
public static class Labels
{
    public static string Of(WorkOrderType t) => t switch
    {
        WorkOrderType.Fault => "Fault",
        WorkOrderType.Preventive => "Preventive",
        _ => "Other",
    };

    public static string Of(Priority p) => p switch
    {
        Priority.Low => "Low",
        Priority.Medium => "Medium",
        Priority.High => "High",
        _ => "Urgent",
    };

    public static string Of(WorkOrderStatus s) => s switch
    {
        WorkOrderStatus.Reported => "Reported",
        WorkOrderStatus.InProgress => "In progress",
        WorkOrderStatus.Waiting => "Waiting for parts / contractor",
        _ => "Done",
    };
}
