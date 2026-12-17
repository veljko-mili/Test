# Changelog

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
