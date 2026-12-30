# FM Maintenance

A Windows desktop program for facility-management maintenance tracking, with the BIM model exported from Revit.

## What it does
- **Project**: one `.fmdb` file (a SQLite database) holds the orders, companies, people and drawings. The IFC models are copied into a `Models` folder next to it, DWG, DXF and PDF plans into `Drawings`, and documents into `Documents`. Several people can work on the same project file on a shared drive.
- **Overview**: open, urgent and overdue orders, recurring work due in the next 7 days, the cost for the current month (in the project's currency, and a second one if you turn it on), and documents that have expired or expire in the next 30 days.
- **Work orders**: one place for everything (repairs, inspections, preventive work). Each order has a type, priority, status, location, due date, company and person, cost and notes. You can search, filter by status with one click, change the status in the side panel, and export to Excel (CSV).
- **Elements of an order**: each can be marked as done on its own, listed by level and room (with columns you choose, also as a CSV file); on the plan each is a dot.
- **Undo / redo** (Ctrl+Z, Ctrl+Y) for all changes in the project, also with a colleague working on it.
- **Recurring orders**: weekly, monthly, every 3 or 6 months, yearly, or every N days, weeks or months. When an order is marked Done, the next one is created automatically.
- **People**: a card for each company with its own people. A company that takes over the facility can add and change its own people. Orders are assigned to a company and, optionally, a person.
- **Start screen**: a card for each project with its open, urgent and overdue orders and a picture of the model or your own picture; pin the ones you use most.
- **3D model (IFC)**:
  - drawn by the graphics card (DirectX 11), smooth also with large models;
  - several models at once (architecture, structure, building services…), added several at a time, each shown or hidden on its own;
  - walking through the building (Alt or the Walk button): W A S D, up stairs, walls stop you, doors let you through (also closed ones), starting on the level you choose; ghost mode flies through walls;
  - large models are drawn faster: far and small elements are left out, far complex elements are drawn simplified, and what is hidden behind walls is not drawn (FPS box to see the effect);
  - an element tree by level or by category, with an eye to hide and show each branch, and element properties (Revit parameters) with search;
  - elements with open orders are coloured by priority;
  - "Show in model" from an order;
  - Space zooms to the selection (or the whole model); the view rotates around the selection, or around the point under the mouse;
  - **Plan + 3D**: the floor plan of a level (made from the model, with the rooms) next to the 3D view; work orders are pins on both, and a new order is made by clicking its place; a click on the plan lets you walk from there, and rooms can be renamed;
  - selection sets: groups of elements with a name, kept in the project;
  - the wheel zooms to what is under the mouse, without a limit;
  - plan view cut like a Revit view range, and sections placed by clicking a surface (several at once, also sloped);
  - the mouse as in Revit: box selection with Shift, a right-click menu with Hide, Isolate, Show all and Select similar;
  - thin black edges on the elements (thinner with distance, none far away), and the element under the mouse lights up; the grid on/off;
  - a view cube with a compass: click a side, an edge or a corner, turn the ring, or turn the view by 90°;
  - Models tab: the project's models, **Update** each to a new export with a change report, and the last 3 versions to go back to.
- **Documentation**: manuals, warranties, certificates, designs, contracts, photos… in a folder tree as in Explorer (your own folders and sub-folders, moved by dragging), added with a button or by dragging files in. Search, an optional expiry date with a warning 30 days before, links to model elements (shown in the element's Properties) and attachments to work orders.
- **Linking orders to elements**: one order can have many elements. You can link them in several ways:
  - Ctrl+click in 3D;
  - tree checkboxes;
  - selecting by parameters (conditions with AND/OR; filters can be saved);
  - "Link elements…" from the order form.
- **Floor plans (DWG, DXF, PDF)**:
  - load a plan (or a page of a PDF) onto a level and align it with the model by 2 points (as in Dalux);
  - plan view from above;
  - layers on/off (DWG and DXF) and opacity.

An order (or a document) is linked to an element by its IFC GlobalId. If the GlobalId changes after a new export, the link is restored using the FM code parameter (default `Mark`).

## Download
**Releases** → the latest version → `FmMaintenance-win-x64.zip`. Unzip it and run `FmMaintenance.exe`. .NET is included and nothing needs to be installed. To remove the program, delete the folder.

## Exporting from Revit
File → Export → IFC. Recommended: IFC 2x3 Coordination View 2.0 or IFC4 Reference View, with
"Export Revit property sets" and "Export base quantities" turned on.

## Structure
| Project | Description |
|---|---|
| `src/Fm.Core` | Models, SQLite database, overview logic, filters (no UI) |
| `src/Fm.Ifc` | Reading IFC files with xBIM: the tree, properties, parameter index and 3D geometry |
| `src/Fm.Drawings` | Reading DWG/DXF files (ACadSharp) and PDF pages (Docnet), and cutting the model to a floor plan |
| `src/Fm.App` | The WPF program (Helix Toolkit for 3D: DirectX 11 drawing, WPF for the camera and mouse) |
| `tests/*` | xUnit tests |

## Development
- .NET 8 SDK on Windows (Visual Studio 2022 or `dotnet build FmMaintenance.sln`).
- The IFC tests use the public sample `AC20-FZK-Haus.ifc` in `tests/data/`, and if present `second.ifc` (another building, for several models) and `big.ifc` (a large model, for timings). They are not in the repo; CI downloads them.
- Release text: `.github/release-notes/<tag>.md`; the build of the tag writes it into the GitHub release together with the zip.
- `FM_RENDERER=wpf` draws the 3D view with WPF instead of DirectX (for comparison or old computers).

## Libraries
- [xBIM](https://github.com/xBimTeam) (CDDL)
- [Helix Toolkit](https://github.com/helix-toolkit/helix-toolkit) (MIT), with [SharpDX](https://github.com/sharpdx/SharpDX) (MIT) for DirectX
- [ACadSharp](https://github.com/DomCR/ACadSharp) (MIT)
- [Docnet](https://github.com/GowenGit/docnet) (MIT) with [PDFium](https://pdfium.googlesource.com/pdfium/) (BSD-3-Clause / Apache-2.0)
- [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) (MIT)
- Microsoft.Data.Sqlite (MIT)
- Dapper (Apache-2.0)
