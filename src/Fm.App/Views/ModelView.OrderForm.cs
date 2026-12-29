using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Media3D;
using Fm.Core;
using Fm.Ifc;

namespace Fm.App.Views;

/// <summary>
/// The short work order form on the right of the plan and the 3D view: a click on either of them chooses the place;
/// the level, the room and the element fill themselves in.
/// </summary>
public partial class ModelView
{
    private enum FormClick { None, Place, Elements }

    private WorkOrderEditor? _form;
    private WorkOrder? _formOriginal;
    private FormClick _formClick;
    // What the form filled in by itself; it is replaced when the pin moves, what you typed is not
    private string? _autoElement, _autoLocation, _autoEquipment;

    internal bool IsOrderFormOpen => _form is not null;
    internal WorkOrderEditor? OrderFormEditor => _form;
    internal bool IsChoosingPlace => _formClick == FormClick.Place;

    /// <summary>Opens the form for a new order (or a saved one, to change its place).</summary>
    /// <param name="choosePlace">The next click chooses the place, also when the order already has one.</param>
    /// <returns>False without a model: there is nothing to put a pin on.</returns>
    public bool StartOrderForm(WorkOrder original, WorkOrder? draft = null, bool choosePlace = false)
    {
        if (_vm?.Db is null) return false;
        if (_model is null)
        {
            StatusText.Text = "Load a model first.";
            return false;
        }
        if (IsPicking) FinishPicking(accept: false);
        CloseOrderForm();
        SetRenaming(false);
        bool planWasOpen = IsSplit;
        SplitButton.IsChecked = true;
        RightTabs.SelectedItem = PropertiesTab;

        _formOriginal = original;
        _form = new WorkOrderEditor((draft ?? original).Clone(), _vm);
        _autoElement = _autoLocation = _autoEquipment = null;
        OrderForm.DataContext = _form;
        OrderForm.Visibility = Visibility.Visible;
        bool isNew = original.Id == 0;
        FormTitle.Text = isNew ? "New work order" : $"Work order {original.Number}";
        FormSave.Content = isNew ? "Create work order" : "Save";

        // An order made from elements is where they are
        var o = _form.Order;
        if (o.Place is null && o.Elements.Select(e => _model.ByGlobalId.GetValueOrDefault(e.Guid)).FirstOrDefault(e => e is not null && _parts.ContainsKey(e.Label)) is { } el)
        {
            var (at, level) = MiddleOf(el);
            if (_lastPick is { } pick && pick.Label == el.Label) at = pick.Point;
            if (!planWasOpen && !SameFloor(level, SplitLevel)) SetSplitLevel(level); // a level you chose stays
            _ = PutPinAsync(at, level, null, look: false);
        }
        else if (o.Place is { } place && !SameFloor(place.Level, SplitLevel)) SetSplitLevel(ListName(place.Level));
        SetFormClick(choosePlace || o.Place is null && o.Elements.Count == 0 ? FormClick.Place : FormClick.None);
        FormChanged();
        Dispatcher.BeginInvoke(() => { if (_form is not null && !string.IsNullOrEmpty(PlaceText.Text)) FormTitleBox.Focus(); }, System.Windows.Threading.DispatcherPriority.Input);
        return true;
    }

    internal void CloseOrderForm()
    {
        if (_form is null) return;
        _form = null;
        _formOriginal = null;
        _draftPin = null;
        _formClick = FormClick.None;
        OrderForm.Visibility = Visibility.Collapsed;
        OrderForm.DataContext = null;
        Viewport.Cursor = Plan.Cursor = null;
        PlanHint.Text = PlanHintText;
        RefreshPins();
        SyncPlanChosen();
    }

    private const string PlanHintText = "Click: walk there · Drag: move · Wheel: zoom · Right click: menu";

    private void SetFormClick(FormClick mode)
    {
        _formClick = mode;
        Look.SetIsActive(MovePinButton, mode == FormClick.Place);
        Look.SetIsActive(MoreElementsButton, mode == FormClick.Elements);
        MovePinButton.Content = mode == FormClick.Place ? "Click the place…" : _form?.Order.Place is null ? "Choose the place" : "Move the pin";
        MoreElementsButton.Content = mode == FormClick.Elements ? "Done" : "+ More elements";
        PlanHint.Text = mode switch
        {
            FormClick.Place => "Click a place or an element to put the pin there, on the plan or in 3D",
            FormClick.Elements => "Click elements to add them to the order or take them off, on the plan or in 3D",
            _ => PlanHintText,
        };
        Viewport.Cursor = mode == FormClick.None ? null : Cursors.Cross;
    }

    private void MovePin_Click(object sender, RoutedEventArgs e) => SetFormClick(_formClick == FormClick.Place ? FormClick.None : FormClick.Place);
    private void MoreElements_Click(object sender, RoutedEventArgs e) => SetFormClick(_formClick == FormClick.Elements ? FormClick.None : FormClick.Elements);

    // ---------- Clicks ----------

    private async void FormClickedOnPlan(PlanData data, Point at, ElementInfo? hit)
    {
        if (_formClick == FormClick.Elements) { ToggleFormElement(hit); return; }
        if (_formClick != FormClick.Place) return;
        await PutPinAsync(PointOn(data, at, hit), data.Level, hit, look: true);
    }

    /// <summary>A click in the 3D view while the form is open.</summary>
    internal async Task FormClickedIn3DAsync(Point screen)
    {
        if (Pick(screen) is not { } hit || _model is null) return;
        var el = _labelByModel.TryGetValue(hit.Part, out var label) ? _model.Find(label) : null;
        if (el?.IfcType is "IFCSPACE" or "IFCGRID") el = null;
        if (_formClick == FormClick.Elements) { ToggleFormElement(el); return; }
        if (_formClick != FormClick.Place) return;
        // On your side of the surface: a click on a wall is in the room you see it from
        var n = hit.Normal;
        if (Viewport.Camera is ProjectionCamera cam && Vector3D.DotProduct(n, cam.LookDirection) > 0) n = -n;
        await PutPinAsync(hit.Point, LevelOf(el, hit.Point.Z), el, look: false, inFront: hit.Point + n * 0.15);
    }

    /// <summary>Puts the pin of the form at a place; the level, room and element are filled in.</summary>
    internal async Task PutPinAsync(Point3D at, string? level, ElementInfo? el, bool look, Point3D? inFront = null)
    {
        if (_form is not { } form || _vm is null || _model is not { } model) return;
        level ??= LevelAt(at.Z);
        if (el is not null && _formOriginal is { Elements.Count: 0 }) SetAutoElement(form, el);
        else if (el is null && _autoElement is not null) SetAutoElement(form, null);
        string? room = null;
        if (level is not null)
        {
            form.Order.Place = ToPlace(at, level, null);
            SetDraftPin();
            FormChanged();
            try
            {
                var data = await PlanOf(level);
                if (!ReferenceEquals(form, _form) || !ReferenceEquals(model, _model)) return;
                var p = inFront ?? at;
                room = data.RoomAt(new Point(p.X, p.Y))?.Label;
            }
            catch (Exception) { /* the order is made without a room */ }
        }
        form.Order.Place = ToPlace(at, level, room);
        Fill(form, level, room, el);
        SetFormClick(FormClick.None);
        SetDraftPin();
        FormChanged();
        if (SameFloor(level, SplitLevel)) Plan.Reveal(new Point(at.X, at.Y));
        if (look && Plan.Data is { } shown) FollowPlan(at, el, shown);
        FormTitleBox.Focus();
    }

    private void SetDraftPin()
    {
        if (_form?.Order is not { Place: { Level: { } level } place } o) return;
        _draftPin = new PlanPin(o, _form.OrderNumber.ToString(), DraftColor, FromPlace(place), level) { IsDraft = true };
        RefreshPins();
    }

    /// <summary>Location and equipment follow the pin as long as you did not write something else.</summary>
    private void Fill(WorkOrderEditor form, string? level, string? room, ElementInfo? el)
    {
        var o = form.Order;
        var location = string.Join(", ", new[] { level, room }.Where(t => !string.IsNullOrWhiteSpace(t)));
        if (string.IsNullOrWhiteSpace(o.Location) || o.Location == _autoLocation || o.Location == level) o.Location = _autoLocation = location;
        if (string.IsNullOrWhiteSpace(o.Equipment) || o.Equipment == _autoEquipment) o.Equipment = _autoEquipment = el?.DisplayName ?? (_autoEquipment is null ? o.Equipment : null);
    }

    private void SetAutoElement(WorkOrderEditor form, ElementInfo? el)
    {
        if (form.Elements.FirstOrDefault(e => e.Guid == _autoElement) is { } old) form.Elements.Remove(old);
        _autoElement = null;
        if (el is null || string.IsNullOrEmpty(el.GlobalId) || form.Elements.Any(e => e.Guid == el.GlobalId)) return;
        form.Elements.Add(ToOrderElement(el));
        _autoElement = el.GlobalId;
    }

    private void ToggleFormElement(ElementInfo? el)
    {
        if (_form is null || el is null || string.IsNullOrEmpty(el.GlobalId)) return;
        if (_form.Elements.FirstOrDefault(e => e.Guid == el.GlobalId) is { } there) _form.Elements.Remove(there);
        else _form.Elements.Add(ToOrderElement(el));
        FormChanged();
    }

    /// <summary>The place in words, and the elements of the order blue in 3D and orange on the plan.</summary>
    private void FormChanged()
    {
        if (_form is not { } form || _model is null) return;
        var place = form.Order.Place;
        PlaceText.Text = place?.Text ?? "";
        PlaceText.Visibility = place is null ? Visibility.Collapsed : Visibility.Visible;
        NoPlaceText.Visibility = place is null && form.Elements.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SetSelection(form.Elements.Select(e => _model.ByGlobalId.TryGetValue(e.Guid, out var el) ? el.Label : (int?)null).OfType<int>().ToList());
        SyncPlanChosen();
    }

    private void FormRemoveElement_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: OrderElement el } || _form is null) return;
        _form.Elements.Remove(el);
        FormChanged();
    }

    // ---------- Documents ----------
    private void FormDocuments_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void FormDocuments_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) _form?.AttachNewFiles(Owner, files);
        e.Handled = true;
    }

    private void FormAttach_Click(object sender, MouseButtonEventArgs e) => _form?.ChooseDocuments(Owner);

    private void FormRemoveDocument_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ViewModels.DocumentRow d }) _form?.Documents.Remove(d);
    }

    // ---------- Buttons ----------

    private void FormSave_Click(object sender, RoutedEventArgs e) => SaveOrderForm();

    /// <summary>Saves the order of the form and closes it. Returns false when something is missing.</summary>
    internal bool SaveOrderForm()
    {
        if (_form is not { } form || _vm is null) return false;
        CommitFormField();
        if (string.IsNullOrWhiteSpace(form.Order.Title))
        {
            Ui.Show(Owner, "Enter a title for the order.", "Work order", MessageBoxButton.OK, MessageBoxImage.Warning);
            FormTitleBox.Focus();
            return false;
        }
        form.Apply();
        var order = form.Order;
        bool isNew = order.Id == 0;
        try { _vm.SaveOrder(order); }
        catch (Exception ex)
        {
            Ui.Show(Owner, ex.Message, "Work order", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        CloseOrderForm();
        StatusText.Text = $"Work order {order.Number} {(isNew ? "created" : "saved")}.";
        return true;
    }

    private void FormCancel_Click(object sender, RoutedEventArgs e) => CloseOrderForm();

    /// <summary>Goes on in the full form (repeating, cost, notes…) with what is filled in here.</summary>
    private void FormAllFields_Click(object sender, RoutedEventArgs e)
    {
        if (_form is not { } form || _formOriginal is not { } original) return;
        CommitFormField();
        form.Apply();
        CloseOrderForm();
        NewOrderRequested?.Invoke(original, form.Order);
    }

    private void CommitFormField()
    {
        if (Keyboard.FocusedElement is FrameworkElement fe && OrderForm.IsAncestorOf(fe))
            fe.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
    }

    /// <summary>"+ New work order" when nothing is selected: first the place.</summary>
    private void NewOrderHere_Click(object sender, RoutedEventArgs e) => StartOrderForm(new WorkOrder());
}
