using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Fm.Core;
using Fm.Ifc;

namespace Fm.App.Views;

/// <summary>
/// Names of rooms: those given in the project go before those in the IFC file. They are written directly on the floor
/// plan ("Rename rooms", or a right click).
/// </summary>
public partial class ModelView
{
    private PlanRoom? _editedRoom;

    internal bool IsRenamingRooms => RenameRoomsButton.IsChecked == true;
    internal bool IsRoomEditorOpen => _editedRoom is not null;

    /// <summary>Gives the rooms of the models the names from the project (by GlobalId, or else by number and level).</summary>
    private void ApplyRoomNames()
    {
        if (_model is null || _vm is null) return;
        var byGuid = _vm.RoomNames.ToDictionary(r => r.Guid, StringComparer.Ordinal);
        var byNumber = _vm.RoomNames.Where(r => r.Number is not null).GroupBy(r => (r.Number, r.Level)).ToDictionary(g => g.Key, g => g.Last());
        bool changed = false;
        foreach (var el in _model.Elements.Values)
        {
            if (!el.IsRoom) continue;
            var name = byGuid.TryGetValue(el.GlobalId, out var r) || el.RoomNumber is not null && byNumber.TryGetValue((el.RoomNumber, el.Storey), out r) ? r.Name : null;
            if (el.GivenName == name) continue;
            el.GivenName = name;
            changed = true;
            if (_nodeByLabel.TryGetValue(el.Label, out var node)) node.NameChanged();
        }
        if (!changed) return;
        Plan.Refresh();
        _rooms.Clear();
    }

    private void RenameRooms_Changed(object sender, RoutedEventArgs e) => SetRenaming(IsRenamingRooms);

    private void SetRenaming(bool on)
    {
        if (on && IsOrderFormOpen) on = false; // a click means the place there
        if (on && Plan.Data is { Rooms.Count: 0 })
        {
            StatusText.Text = "The model has no rooms on this level.";
            on = false;
        }
        if (RenameRoomsButton.IsChecked != on) RenameRoomsButton.IsChecked = on;
        if (!on) EndRoomEditor(save: true);
        if (IsOrderFormOpen) return;
        PlanHint.Text = on ? "Click a room and write its name · Enter: save · Esc: stop" : PlanHintText;
        Plan.Cursor = on ? Cursors.IBeam : null;
    }

    private void RenameRoomAt(Point at)
    {
        EndRoomEditor(save: true);
        if (Plan.Data?.RoomAt(at, 0) is { } room) EditRoom(room);
    }

    /// <summary>A text box on the room, with its name.</summary>
    internal void EditRoom(PlanRoom room)
    {
        EndRoomEditor(save: true);
        _editedRoom = room;
        RoomNameBox.Text = room.Element.GivenName ?? room.Element.RoomName ?? "";
        RoomNameBox.Visibility = Visibility.Visible;
        PlaceRoomEditor();
        RoomNameBox.Focus();
        RoomNameBox.SelectAll();
    }

    private void PlaceRoomEditor()
    {
        if (_editedRoom is not { } room) return;
        var p = Plan.ToScreen(room.LabelAt);
        RoomNameBox.Margin = new Thickness(p.X - RoomNameBox.Width / 2, p.Y - 17, 0, 0);
    }

    /// <summary>Closes the text box; an empty text goes back to the name in the model. Returns false when none was open.</summary>
    internal bool EndRoomEditor(bool save)
    {
        if (_editedRoom is not { } room) return false;
        _editedRoom = null; // first: saving refreshes everything
        RoomNameBox.Visibility = Visibility.Collapsed;
        if (save) RenameRoom(room, RoomNameBox.Text);
        return true;
    }

    private void RoomName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        EndRoomEditor(save: true);
    }

    private void RoomName_LostFocus(object sender, RoutedEventArgs e) => EndRoomEditor(save: true);

    internal void RenameRoom(PlanRoom room, string text)
    {
        if (_vm?.Db is null || Plan.Data is not { } data) return;
        var el = room.Element;
        var name = text.Trim();
        if (name == el.RoomName) name = ""; // the same as in the model
        if (name == (el.GivenName ?? "")) return;
        var old = room.Label;
        var orders = OrdersIn(data, room, new[] { old }).ToList();
        try
        {
            el.GivenName = name.Length == 0 ? null : name; // the new text for the orders
            _vm.RenameRoom(new RoomName { Guid = el.GlobalId, Number = el.RoomNumber, Level = el.Storey, Name = name },
                orders.Select(o => NewRoomTexts(o, old, room.Label)).ToList(), (data.Level, old, room.Label));
            _rooms.Clear();
            Plan.Refresh();
            StatusText.Text = name.Length == 0 ? $"The room is \"{room.Label}\" again, as in the model."
                : $"The room is now \"{room.Label}\"" + (orders.Count > 0 ? $", also in {Look.Count(orders.Count, "work order")}." : ".");
        }
        catch (Exception ex) { Ui.Show(Owner, ex.Message, "Rooms", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    /// <summary>Orders whose place is in a room and that have one of these texts for it.</summary>
    private IEnumerable<WorkOrder> OrdersIn(PlanData data, PlanRoom room, IReadOnlyCollection<string> texts) => _vm!.AllOrders.Where(o =>
        o.Place is { Room: { } text } p && texts.Contains(text) && SameFloor(p.Level ?? LevelAt(FromPlace(p).Z), data.Level)
        && data.RoomAt(new Point(FromPlace(p).X, FromPlace(p).Y)) == room);

    private static (long, string?, string?) NewRoomTexts(WorkOrder o, string old, string now) =>
        (o.Id, now, o.Location is { } l && l.EndsWith(old, StringComparison.Ordinal) ? l[..^old.Length] + now : o.Location);

    /// <summary>
    /// Orders made before the program knew the numbers of rooms have "Rooms" or only the name: they get the text the room
    /// has now.
    /// </summary>
    private void SyncOrderRooms(PlanData data)
    {
        if (_vm?.Db is null || IsOrderFormOpen) return;
        var changes = new List<(long, string?, string?)>();
        foreach (var room in data.Rooms)
        {
            var before = new[] { room.Element.Name, room.Element.RoomName, room.Element.RoomNumber }.OfType<string>().Where(t => t.Length > 0 && t != room.Label).ToHashSet();
            changes.AddRange(OrdersIn(data, room, before).Select(o => NewRoomTexts(o, o.Place!.Room!, room.Label)));
        }
        if (changes.Count == 0) return;
        foreach (var (id, name, location) in changes) _vm.Db.SetOrderRoom(id, name, location);
        _vm.NotifyChanged();
    }

    // ---------- Right click on the plan ----------

    private void PlanRightClicked(Point at)
    {
        if (Plan.Data is not { } data || IsOrderFormOpen || IsPicking) return;
        PlanMenu(data, at).IsOpen = true;
    }

    internal ContextMenu PlanMenu(PlanData data, Point at)
    {
        var menu = new ContextMenu { PlacementTarget = Plan, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        var order = new MenuItem { Header = "New work order here…" };
        order.Click += async (_, _) =>
        {
            var hit = data.ElementAt(at, 8 / Plan.Scale)?.Element;
            if (StartOrderForm(new WorkOrder())) await PutPinAsync(PointOn(data, at, hit), data.Level, hit, look: true);
        };
        menu.Items.Add(order);
        if (data.RoomAt(at, 0) is { } room)
        {
            menu.Items.Add(new Separator());
            var rename = new MenuItem { Header = $"Rename room \"{room.Label}\"…" };
            // After the menu has closed: it takes the keyboard back
            rename.Click += (_, _) => Dispatcher.BeginInvoke(() => EditRoom(room), System.Windows.Threading.DispatcherPriority.Background);
            menu.Items.Add(rename);
        }
        return menu;
    }
}
