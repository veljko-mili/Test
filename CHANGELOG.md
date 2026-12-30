# Changelog

## v0.2.4

### New – work orders beside the model
- **The open work orders are listed on the right of the Model tab** when nothing is selected, with their status, progress and delay. A click shows an order on the plan and in 3D; **Edit** opens the whole form. "This level" lists only those on the level of the plan. Point at an order and its pin gets larger.
- **A click on a pin** shows the order on the right too, instead of opening a window over the model.

### New – lists of elements
- **The elements of a work order can be folded** by level and room, and the numbers and "Done" check boxes work for a whole level. With more than 20 elements only the levels and rooms are open at first.
- **Columns…** chooses what is shown of each element: the name, level, room, day it was done, and any parameter of the model (Mark, Power, Workset…). The choice is for the whole project. At first only the name is shown.
- **Export elements of orders to Excel (CSV)…** in the File menu: a row for each element, with these columns.
- **Right click in the element tree**: Collapse, Expand and Collapse all.

### New – start page
- **Rename…** in the menu of a project ("•••"). The project file gets the new name too.
- **Remove from list…** asks first. The project's files are never deleted by it.

### Changed
- **Walking with the floor plan beside the 3D view is smoother.** The plan is drawn once and kept as a picture while you walk; clicks on it work as before. Walls are checked faster, and things no longer jump into view late when you walk round a corner. The FPS panel also shows the longest pause.

### Fixed
- In a window that is not full screen the last elements of a work order could not be reached.
- The picture of a project on the start page could show only a corner of the model. It is made again when the model is opened.

### Note
- The project file format is new (version 10). Your projects are upgraded when you open them; **older versions of the program cannot open them after that**, so everyone who works on the same project should update.

## v0.2.3

### New – undo and redo
- **Undo and Redo** in the toolbar of the Model tab and in the File menu, and **Ctrl+Z / Ctrl+Y** on every tab. The button says what it takes back.
- It works for work orders, documents (also deleted files), people and companies, plans, rooms, selection sets, the selection, hidden elements, sections and the level of the plan, up to 100 steps until the project is closed. The camera and walking are not steps, and neither are updating and removing a model.
- When a colleague changed the same data in the meantime, the program asks before it overwrites that.

### New – work orders with many elements
- **Done for each element**: a check box in the panel of the order, in the list on the Model tab and in the order form. The order shows how many are done ("37 / 169 done"), and All / To do / Done show only a part. With the first and the last element the program offers to change the status of the order.
- The elements are listed **by level and room**, with their Mark. The check box of a room is for all elements in it.
- **Each element is a dot on the plan** and in 3D while you look at the order: in the colour of the priority, green when it is done. Dots that are close together are one with a number and come apart when you zoom. The element you are at is a large orange pin.

### Changed
- **The plan stays on the level you chose**, whatever you click and wherever you walk. When you are on another level it says so, with a button to show that level. Only "Show in model" for an order on another level changes it.
- **Going to an element brings you into its room**: you stand a few metres away at eye height where it can be seen, and look up at a lamp or down at a floor box. A thin orange frame marks it.
- With several models the lists show **the levels of one model**, normally the architecture; the other models are placed on them by their height. In the Models tab "Use levels of this model" chooses another one.
- **Esc** clears the selection. While walking the first Esc clears the selection and the second stops walking.

### Note
- The project file format is new (version 9). Your projects are upgraded when you open them; **older versions of the program cannot open them after that**, so everyone who works on the same project should update.

## v0.2.2

### New – walking from the floor plan
- **A click on the floor plan (Plan + 3D) puts you there and you can walk at once** (W A S D). A click on a door, a wall or another element puts you in front of it, looking at it. Esc or Alt stops walking. Without "Follow the plan" a click only selects.
- A right click on the plan has **"New work order here…"** and **"Rename room…"**.

### New – rooms
- Rooms show their **number**, and their name if it is in the IFC. Files that only have the word "Rooms" as the name now show the number, for example "L.S.01".
- **Rename rooms**, above the plan: click a room and write its name. The names are kept in the project; Revit and the IFC are not changed. They are also in the element list and in the work orders of the room, and they stay after an update of the model. An empty name goes back to the one in the model.

### New – selection sets
- **Add to selection set…** in Properties puts the selected elements into a group with a name. The sets are in the element list ("Sets") and in Properties when nothing is selected: a click selects all elements of a set, to look at them or to make a work order for them. Right click a set to rename or delete it.

### New – work orders with several elements
- "Show in model" lists the elements of the order: **Show all** selects them together, the **arrows** or a click in the list go to them one by one. It works the same way for selection sets.

### Fixed
- **The floor plan stays on the level you chose.** It changed to another level when you clicked an element that belongs to one. It changes by itself only when you walk to another floor, or show a work order that is on another floor.
- With several models, elements and work orders of the same floor are shown on the plan also when the models name their levels differently, and a work order gets the level that you see on the plan.
- Space can be typed in the order form while walking.

### Note
- The project file format is new (version 8). Your projects are upgraded when you open them; **older versions of the program cannot open them after that**, so everyone who works on the same project should update.

## v0.2.1

### New – floor plan next to the 3D view
- **Plan + 3D** in the toolbar of the Model tab shows the floor plan of a level on the left and the 3D view on the right. The plan is made from the model: walls, doors, windows, furniture, and the names and areas of the rooms (if the rooms are in the IFC).
- A click on the plan brings the 3D view **into that room** ("Follow the plan"), and a blue mark on the plan shows where you look from, also while walking.
- **Work orders are pins** on the plan and in 3D, in the colour of their priority. A click on a pin opens the order.

### New – work order on the plan
- **+ New work order** on the Model tab opens a short form on the right instead of a window over the model. Click the place on the plan or in 3D: the level, the room and the element fill themselves in.
- An order can have **only a place, without an element** (for example a stain on the ceiling).
- Orders you already have get a pin where their element is. The place can be chosen or changed later from the order form ("Place on the plan…").
- A right click in 3D has **"New work order here…"**.

### New – PDF plans
- A floor plan can also be a **PDF**, next to DWG and DXF. If it has several pages, you choose the page. Align it with 2 points: a PDF has no size in metres. Its white background is see-through. Layers cannot be switched off in a PDF.

### Changed
- **The mouse wheel zooms to what is under the mouse**, in 3D and on plans, and there is no limit any more: you can come close to a lock, or go on through a wall into the room behind it.
- The **arrows of a section** are where you clicked, not in the middle of the section, and they stay there when you move it.
- The **number of a deleted section** is free again: after 1, 2 and 3, delete 2 and the next one is "Section 2".

### Fixed
- An empty frame in the Drawings tab when there were no plans.

### Note
- The project file format is new (version 7). Your projects are upgraded when you open them; **older versions of the program cannot open them after that**, so everyone who works on the same project should update.

## v0.2.0

### New – the whole program has a new look
- A new **icon** and one blue bar on top: the project's name, the tabs and the File menu, without a separate title bar.
- **Start page**: a card for each project with its picture and its numbers. The picture shows only the model, or you can choose **your own picture** (the "•••" menu on the card).
- **Overview, Work orders, People, Documentation and all windows** are rebuilt in the same style.
- **Work orders**: buttons with numbers (Open, Overdue, Reported, In progress…) instead of a list, and the chosen order opens in a **panel on the right**, where you change its status with one click.

### New – currency
- Each project has a **main currency** (EUR if you change nothing), chosen next to the "Overview" title. If you need it, turn on a **second currency**: "Cost this month" then shows both sums and each order has its own currency. Amounts are not converted from one currency to the other.

### New – model
- The elements on the left can be listed by **Level** or by **Category** (doors, pipes, ducts, duct fittings…).
- An **eye** next to every level, category and element hides it in the 3D view and shows it again. A note under the list says what is hidden, with "Show all".
- **Pipes and ducts are separate categories** also in IFC2x3 files, when the export says what each one is.
- One toolbar row with icons; on a narrow window only the icons stay.
- With several elements selected, the panel shows how many are on each level or in each category.
- Every model has a **version number** that goes up with each update.

### Note
- The project file format is new (version 6). Your projects are upgraded when you open them; **older versions of the program cannot open them after that**, so everyone who works on the same project should update.

## v0.1.9

### New – our own view cube
- A new view cube with a **compass** (N, E, S, W). A click on a **side, an edge or a corner** turns the model to that view; the part under the mouse turns blue.
- Drag the **compass ring** to turn the model around. The **small triangles** go to the neighbouring side, and the **curved arrow** (seen from the top or the bottom) turns the view by 90°.
- When the whole model is in sight, it stays in the middle and in sight after every click.
- While walking, the cube turns your head.

### New – doors
- While walking you pass through **all doors, also closed ones**, including doors in walls without an opening and doors exported as another kind of element but named as a door.

### Changed
- **Edges are always black**. They get thinner with distance, and far away there are none. The slider next to "Edges" is gone.
- The X/Y/Z axes in the lower left corner are gone.

### Fixed
- The error "The provided DependencyObject is not a context for this Freezable" when the mouse went over the view cube.
- The program could close without any message while a model was being opened for the first time. The geometry library damaged its memory when it built new kinds of shapes on several processor cores at once; the first shape of each kind is now built alone.

### Note
- The project file format is the same as in v0.1.5 (version 5).

## v0.1.8

### New – edges do not cover the model any more
- **Far elements have lighter edges**, and the edges of far and small elements are left out. Near elements keep their edges as before. On a large model seen from afar the colours of the model show again instead of a dark mass of lines.
- With **"Draw less"** on, elements that are left out (far and small, or hidden behind others) have no edges either.
- A **slider next to "Edges"** sets how strong the edges are: to the left lighter, to the right darker. It starts a little lighter than before (80%).

### New – view cube with words
- The sides of the view cube say **TOP, BOTTOM, LEFT, RIGHT, FRONT and BACK** instead of single letters, and the cube is a little bigger.

### Fixed
- The model's toolbar goes on to a second row when the window is narrow, instead of cutting off the check boxes on the right (Rooms, Edges, Grid, FPS).

### Note
- The project file format is the same as in v0.1.5 (version 5).

## v0.1.7

### New – adding several models at once
- **"+ Add model…"** lets you pick **several IFC files** at once (Ctrl or Shift + click). They are all copied into the project and opened together, with one progress bar.
- A file with the same name as a model already in the project **updates** that model. When there are several such files you are asked once for all of them.
- A file that cannot be read (damaged or not an IFC model) is reported and is not added; the other files are still added.

### New – large models are drawn faster
- **Far and small** elements (only a few pixels on the screen) are left out.
- **Far complex elements** (pipes, fittings, furniture…) are drawn with a **simplified copy** with far fewer triangles. The simplified copies are made in the background while the model opens (not saved).
- What is **hidden behind other elements** (walls, floors) is not drawn. This is checked in the background after the view stops moving.
- With the graphics card the model is drawn in smaller pieces, so these checks can leave out more.
- The new **FPS** box (top right) shows a panel with the frames per second, how much is drawn and what is left out. Its **"Draw less"** switch turns all of this off, to compare the speed.

### New – choosing the level for walking
- A list next to **🚶 Walk** chooses the level where walking starts. The default **"Under the mouse"** works as before. You start on the chosen level at the point nearest to the current view.
- While walking, **Page Up / Page Down** go to the level above / below.

### New – ghost mode
- The **👻 Ghost** button (or **G** while walking) lets you fly **through walls, floors and everything else**, without falling. You fly where you look; **E** goes up, **Q** goes down.
- Turning ghost mode off drops you to the floor below you. The corner box shows "👻 Ghost".

### Note
- The project file format is the same as in v0.1.5 (version 5).

## v0.1.6

### New – the 3D view is drawn by the graphics card
- The model, its edges, the sections and the DWG plans are drawn with **DirectX 11** by the graphics card, instead of by Windows' own 3D drawing. Turning, zooming and walking through large models is much smoother.
- On a computer without a graphics card (or with a very old one) the program still works: Windows draws the view with the processor.
- With very many edges the edges are still left out while the view moves, but only when the computer is too slow to draw them (less than 20 frames per second).

### New – walk through the building
- Press **Alt** (with the mouse over the 3D view) or the **🚶 Walk** button: you stand on the floor under the mouse, with your eyes 1.7 m above it. Alt (or Esc) again goes back to turning the model.
- **W A S D** or the **arrow keys** walk, **Shift** runs, **left drag** looks around, the **mouse wheel** changes the walking speed.
- You walk up **stairs and ramps** and fall down to the floor below; **walls stop you**, while **doors** and openings let you through.
- A box in the corner shows the **level** you are on. A click still selects the element (with its properties).

### New – several models at once
- A project can have **several IFC models** shown together, e.g. architecture, structure and building services. **Models tab → "+ Add model…"**. They are placed by their IFC coordinates.
- Each model has its own card: **show / hide** (remembered in the project), **Update** with the change report, **Remove** and its **earlier versions**.
- The element tree has a branch per model. **Levels with the same name are one level** in the plan view, and the DWG plans and sections work across all models.
- Work orders, documents, "Show in model", "Select by parameters" and "Select similar" work with the elements of every model. The element's properties say which model it is in.
- Adding a model with the same file name as one already in the project offers to **Update** that model instead.

### New – turning around the point under the mouse
- With nothing selected, the view turns around **the point of the model under the mouse** where the drag starts (away from the model: around its middle). With a selection, around the selection, as before.

### Note
- The project file format is the same as in v0.1.5 (version 5). An older version opens a project with several models, but shows only the first one.

## v0.1.5

### Faster opening of large models
- The 3D geometry is computed only the first time a model is opened, and then saved next to it (`Models/<model>.ifc.geom`). Every next opening (also after closing the program or restarting the computer) reads the saved geometry instead of computing it again. Measured on a 70 MB Revit model with 11,300 elements: **26 s → 5 s**.
- The saved geometry belongs to one exact IFC file (size, date and content). After **Update**, or when someone replaces the `.ifc` file by hand, it is made again automatically. The saved geometry of earlier versions is deleted.
- The progress bar shows the phase and the percentage ("Reading …", "Creating 3D geometry…", "Preparing the view…").
- The status line shows how long opening took; hover over it to see each phase.

### Smoother 3D view of large models
- The model is drawn as a few hundred merged pieces instead of one object per element (12,600 on the 70 MB test model). Selecting, hovering, hiding, isolating and sections still work per element; only the piece that changed is merged again (selecting one element: about 20 ms).
- With very many edges (over 100,000 lines) the edges are left out while the view turns and come back as soon as it stops.
- Measured on the 70 MB test model on a computer without a graphics card: turning went from 0.5 to 3.6 frames per second (about 7×). With a graphics card it is much more.

### New – folder tree on the Documentation tab
- The folders are a **tree, as in Windows Explorer**: folders inside folders, opened and closed with ▸ / ▾. The same tree is made on the disk in the project's `Documents` folder.
- **Right-click a folder**: **New folder** (inside it), **Rename** (or F2), **Delete** (or the Delete key). Right-click "All documents" → New folder makes a top-level folder. The **+** button makes a folder inside the selected one.
- **Drag files from Windows Explorer** onto any folder of the tree (onto "All documents" they go to Other).
- **Drag documents** from the list onto a folder to move them there; several at once with Ctrl / Shift. A document with the same name already there asks **"Replace?"**.
- **Drag a folder** onto another folder to move it there with everything inside it, or onto "All documents" to move it to the top. A folder cannot be moved into its own sub-folder.
- Clicking a folder shows only its own documents; "All documents" shows all of them. **Search always looks in all folders.** The Folder column shows the folder's name; hover over it (or look at the Folder box on the right) for its whole path, e.g. "Designs / HVAC".
- **Delete** of a folder deletes its sub-folders too; all their documents move to **Other** (nothing is deleted from the disk).
- **Other** cannot be renamed, moved or deleted. **Work orders** can be renamed or moved; order attachments keep going to it.

### Note
- The project file is updated to a new format (version 5) when it is opened. A project opened in v0.1.5 cannot be opened in v0.1.4 or older.
- The saved 3D geometry (`.ifc.geom`) can be deleted at any time; it is made again on the next opening.

## v0.1.4

### New – Documentation tab
- A new main tab **📁 Documentation** (after Model) for manuals, warranties, certificates, designs, contracts, photos and anything else about the building.
- **Adding files**: "+ Add files…" or drag files from Windows Explorer onto the list or onto a folder. Any file type (PDF, Word, Excel, pictures, DWG…). The files are copied into the project's `Documents` folder, one subfolder per folder in the program.
- **Folders**: Manuals, Warranties, Certificates, Designs, Contracts, Photos, Work orders and Other to start with. Create your own with **+**, rename them (double-click) or delete them; the documents of a deleted folder move to Other.
- A file with the same name in the same folder asks **"Replace?"**: Yes replaces the file and keeps its links and expiry date, No adds nothing.
- **List**: search (name, folder, note, element, order), name, folder, date added, expiry; double-click opens the file in its program.
- **Expiry date** (optional): a warning 30 days before; expired documents are red. "Expired / expiring only" shows just those, and the **Overview** has a new section "Documents – expired or expiring in 30 days".
- **Links to model elements**: "Link selected elements" links what is selected on the Model tab. In the model, the element's **Properties** show its **DOCUMENTS** (click to open) with "+ Link document…". Links use the GlobalId, and the FM code if the GlobalId changes after a new export, as for orders.
- **Attachments to work orders**: the order form has a documents box: "📎 Attach…" chooses documents of the project or adds new files, which go to the **Work orders** folder named "#N name" (e.g. "#12 Invoice.pdf"). Files can also be dragged onto the box.
- **Delete** asks whether to delete the file from the disk too, or only remove it from the list.

### Note
- The project file is updated to a new format when it is opened. A project opened in v0.1.4 cannot be opened in v0.1.3 or older.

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
