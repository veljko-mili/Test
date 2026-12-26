# v0.1.10 – agreed design

The pictures show the agreed look. All names, orders and numbers in them are made-up examples.
All text in the program is in English; what the user types and names from the IFC model stay as they are.

## Look
- Navy #1F4E79, dark navy #163A5B, orange #F28C28, light orange for the selected row #FFF0DF, red #C62828, page #F3F5F8, borders #DDE2E9. Sharp corners, simple line icons, no emoji.
- One orange main button per page; secondary buttons are outlined. Pop-up windows (order, company, person…) get the same look.
- Icon (`app.ico`, `app.svg`) on the .exe, the taskbar and all windows. No white tile behind the logo.

## Start page (`1-start-page`)
- No title bar: the navy panel goes to the top, window buttons on the right. The window can still be dragged, snapped and maximised with a double click.
- Left: logo, name, New project, Open project, totals from all projects, version. No File menu here.
- Right: search, project cards, a dashed tile (click = new project, dropped .fmdb = open it).
- Card: star (pin) on the picture, "…" at the bottom right: Open; Change picture… (copied into the project folder, fills the frame); Use the model picture (grey while there is no own picture); Pin / Unpin; Open folder; Remove from list (files stay on disk).
- The automatic picture shows only the model, filling the frame (no cube, axes or hint text).

## Project window
- Navy bar at the top: logo, project name, "‹ All projects", tabs with an orange underline, overdue count on Work orders, File, window buttons.

## Overview (`2-overview`, `2-overview-currency`)
- Clicking a number opens those orders. Overdue orders say how many days late.
- Recurring work and expiring documents side by side; with no expiring documents, recurring work takes the full width.
- Currency next to the title: one main currency per project (EUR for new projects). A second one exists only when "Use a second currency" is ticked.
- With one currency the order only shows it next to the cost; with two, the order chooses between them. Amounts are added per currency and never converted. The orders table and the Excel export show the currency.
- Old orders without a currency use the main one. Turning the second currency off while orders use it: warn with the count, change nothing.
- The project format changes: older projects open normally, older program versions may not open the new ones (put this in the release notes).

## Work orders (`3-work-orders`)
- Filter buttons with counts, search, company/person filter, new filter by type.
- Panel on the right for the selected order; the status is changed there. Closing it gives the table the full width. Double click opens the whole order.
- "Waiting" is the short text for "Waiting for parts / contractor" (full text in the tooltip).

## People (`4-people`)
- Search over companies and people, company cards with open / overdue counts, contact details (click copies phone or email), people, open orders of the company. Delete is under "•••"; right click on a person: edit, show orders, delete.

## Model (`5-model-level`, `5-model-category`, `5-model-models`)
- Tools in one row, in groups. On a narrow window the texts under the icons disappear. Plan view shows its level list and cut height next to it.
- Elements: switch Level (level → category → element) / Category (category → level → element). The check box selects, the eye hides and shows; "n categories hidden – Show all".
- IFC2x3 flow segments and fittings are split into pipes and ducts by their type; without that information they stay together.
- Properties: new order, link to an order, zoom, work orders, documents, parameters with search, FM code.
- Models: a card per model with Update, Reload, earlier versions with Restore; Remove is under "•••". Sections and Drawings get the same look.
- The 3D view, movement and the view cube do not change.

## Documentation (`6-documentation`)
- Folders as now, coloured file types, new filters Expiring and Expired, details on the right, Delete under "•••". "All documents" also shows the folder column.

## Not in this version
- Floor plan and 3D side by side when creating an order.
- Hiding the left and right panels on the Model tab.
