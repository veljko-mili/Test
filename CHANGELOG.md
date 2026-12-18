# Changelog

## v0.1.3

### New – the 3D view works like Revit
- **Sections**:
  - **Section** in the toolbar (or "Add section" in the new **Sections** tab), then a click on a surface places a section there: on a wall, a floor or a sloped roof, following the surface exactly;
  - several sections at once: only what is inside all of them is shown;
  - the selected section is blue with two small arrows to drag it; they keep their size at any zoom, are never hidden by the model and light up under the mouse;
  - the other sections are grey, without arrows;
  - select a section by clicking its outline or its row in the list;
  - the list has on/off, ⇄ to show the other side, 🗑 to delete, and double-click to rename;
  - sections are not saved with the project.
- **Mouse**:
  - left drag rotates, right drag or the wheel button pans;
  - Shift + right drag also rotates;
  - **Shift + left drag selects with a box**: from left to right only elements fully inside, from right to left also those it touches;
  - Ctrl adds to the selection.
- **Right-click menu**:
  - **Hide** and **Isolate** (also the keys H and I);
  - **Show all**;
  - **Select similar** (same Revit type, "Family and Type");
  - Zoom to selection.

  The status line shows "N hidden · Show all" while anything is hidden. Hidden elements are not saved.
- **Edges**: thin dark lines on the edges of every element, so parts and neighbouring elements of the same colour can be told apart. **Edges** in the toolbar turns them off; for very large models (over 20,000 elements) they start off.
- The element under the mouse **lights up**, so you see what a click will select.

### Changed
- The old section bar (X / Y / Z with a slider) is replaced by the sections above.

## v0.1.2

### Fixed
- **DWG plans no longer freeze the program.** The plan is read and prepared in the background, small details are simplified, and lines stay sharp at every zoom. The window stays usable while a plan loads.
- "1 shape skipped" instead of "1 shapes".

### New
- **Space = Fit**: with nothing selected it shows the whole model (in plan view, the level); with a selection it zooms to it. The Fit button does the same. Space still types a space in text boxes.
- **Rotation centre**: the view rotates around the selected element(s), or around the model when nothing is selected.
- **Plan view like a Revit view range**: everything between the level and the cut height (1 m by default, editable and saved per project) is shown, cut walls show dark, including elements of other levels in that range. The DWG lies at the cut height.
- **Section**: one plane along X, Y or Z, moved with the slider or by dragging the blue arrows in 3D; ⇄ shows the other side.
- **Grid** on/off for the Revit grid lines.
- **Right panel tabs: Properties / Models / Drawings.** Clicking an element opens Properties. Properties has a search box, and a note when the IFC has no Revit property sets.
- **Models tab**:
  - file, size, IFC schema, the application that exported it, element and level counts;
  - which elements are incomplete because a 3D shape could not be built, with a link to the 3D log;
  - a warning when the IFC was exported without Revit property sets;
  - **Update…** to a new export, with a report of added, removed and changed elements (removed elements with work orders are listed first);
  - the last 3 files are kept as earlier versions and can be restored;
  - show / hide, reload and remove.
- **Start screen with project cards**:
  - each card shows the name, folder, last opened, open / urgent / overdue orders and a picture of the model;
  - ★ pins a project to the top; right-click → Remove from list or Open folder;
  - a missing file shows a warning;
  - the program no longer opens the last project by itself. File → Projects returns to the start screen.

### Changed
- Projects are upgraded (database v3: models and their versions) when opened. After that they cannot be opened with v0.1.1, so keep a copy of the `.fmdb` file if you need to go back.

## v0.1.1

### Fixed
- **Empty 3D view.** Some models showed the tree and properties, but the 3D view stayed empty with "Processing halted due to model error". Now a shape that xBIM cannot build is skipped and the rest of the model is shown. The status bar shows how many shapes were skipped, and the details are saved next to the model in `<model>.ifc.3d-log.txt`.

### New
- **English** throughout the program.
- **Recurring work orders**: weekly, monthly, every 3 or 6 months, yearly, or every N days, weeks or months. When one is marked Done, the next one is created automatically. The Preventive tab is gone and existing plans become recurring orders, so there is one place for everything.
- **People tab**: company cards with their own people. Orders are assigned to a company and, optionally, a person. Existing assignee names are moved into the company "Internal team".
- **Select elements by Revit parameters**:
  - conditions combined with AND/OR, with values listed from the model;
  - saved filters;
  - the selection can be linked to an order.
- **One order, many elements.** Elements can be linked by:
  - Ctrl+click in 3D;
  - tree checkboxes;
  - a parameter filter;
  - "Link elements…" from the order form.

  If the GlobalId changes after a new export, links are restored with the FM code parameter (default `Mark`).
- **DWG/DXF floor plans in the model view**:
  - assign a plan to a level and align it with 2 points;
  - plan view from above;
  - layers on/off and opacity.

### Changed
- The program is now called **FM Maintenance** (`FmMaintenance.exe`, `FmMaintenance-win-x64.zip`). Settings from v0.1.0 are carried over.
- Projects from v0.1.0 are upgraded automatically when they are opened. After that they should not be opened with v0.1.0, so keep a copy of the `.fmdb` file if you need to go back.
