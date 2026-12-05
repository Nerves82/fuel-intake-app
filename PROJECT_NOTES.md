# Project notes

Decisions and rules for the Fuel Assistance Intake app. Update this file when a decision
changes, so every contributor (and every Claude session) works from the same facts.

Full plan: "Fuel Assistance Intake App — Development Plan" (Claude doc, Nov 2026).

## Decisions

| Area | Decision |
| --- | --- |
| Rollout | Phase 1 desktop app, then phase 2 web app with Microsoft 365 |
| UI | Blazor (Razor components) in `FuelIntake.UI`, shared by both hosts |
| Desktop host | WPF + BlazorWebView, .NET 10, self-contained win-x64 |
| Offline use | Not needed |
| Storage | Existing SharePoint client folders; one `intake.json` per client + generated PDFs |
| Sign-in (phase 2) | Microsoft Entra ID; Graph calls act as the signed-in user |
| PDFs | PDFsharp / MigraDoc (MIT) |
| Distribution (phase 1) | Portable folder in the Crisis Fuel SharePoint library, synced by OneDrive; a launcher copies it locally before running |
| Repo | Private GitHub repo; currently `Nerves82/fuel-intake-app`, to move to a NEKCA organization later |

## Laptop test results

- 2026-11-20, build 0.1.3, NEKCA laptop: runs without admin rights. SmartScreen shows
  "Unknown publisher" the first time (More info → Run anyway). Ran from Downloads and from
  the synced Crisis Fuel folder. WebView2 present (157.x). Write access OK to Documents,
  the client files folder, OneDrive and the synced Crisis Fuel team folder.
- Lesson: the desktop project must target a Windows 10 SDK TFM
  (`net10.0-windows10.0.19041.0`), or WebView2 fails at start-up with a missing
  `Microsoft.Windows.SDK.NET` assembly.

## Phase 1 data locations (desktop)

- Client files folder: chosen under **Staff, vendors & settings → Data folder**; default
  `Documents\Client Files - Fuel 26-27`. The choice is saved per Windows user in
  `%LOCALAPPDATA%\FuelIntake\data-folder.json`, outside the versioned app folder, so new versions
  keep it. To use SharePoint: sync the document library with OneDrive, then choose the synced folder.
  The app labels folders OneDrive keeps in sync (read from the user's OneDrive settings in HKCU).
- A chosen folder that's missing is never created (that would keep client files on the laptop only);
  the app shows the problem and lets staff pick again. The default folder is created when missing.
- Switching folders closes the open client first, can copy the lists and saved test data sets
  (never overwriting), and never moves client folders.
- Client folders: `<client files folder>\Last, First\intake.json`
  (existing workbook-era folders show up too; opening one starts a new intake from the folder name).
- Test clients: folders starting with `_TEST ` (made-up data only).
- Lists and settings: `<client files folder>\_Fuel Intake Settings\`
  `staff.json`, `vendors.json`, `settings.json` (created empty on first run).
  They live inside whichever client files folder is chosen, so everyone pointed at the synced SharePoint folder
  shares one copy (staff, vendors, settings, compliance standards, test data sets).
- Staff on the default Documents folder, or any folder OneDrive doesn't sync, get a warning on the clients page and
  the data folder card ("Only on this computer", `DataFolderRules.NotSharedReason`): their clients and settings
  wouldn't reach the team. The default counts as not shared even when Documents is backed up to the user's own
  OneDrive, since that's still only theirs.
- New client folders get the consent forms copied from the Masters template folder.
- Logs: `%LOCALAPPDATA%\FuelIntake\logs`.

## Previewing screens without Windows

`dotnet run --project src/FuelIntake.DevHost` serves the screens with fake data at a local URL.
Shortcut: `/?sample=1&screen=Household`. In an offline sandbox use `-p:OfflinePreview=true`
(static rendering only: good for screenshots, not clicking).

## Test data
- Built-in practice cases live in `SampleIntakes.All` (Core). Each one uses SSNs starting 000 and
  555 phone numbers. Cases: single senior/oil, family of 4/disconnect, over income/denied/phone app,
  household of 10/propane with fees and invoice, multigenerational SSDI+SSI/pellets, shelter/kerosene/
  second crisis, Vermont Fuel Assistance application (201SF) only (201SF standard, every VT Eligibility Review
  answer, no crisis order), and "Needs fixing" (deliberate errors for Review-tab practice; `HasErrors` exempts it
  from the no-errors test).
- **Save as test data set** is on the Review tab of a **test client only**. A real client can never be
  saved as a set, because its SSNs and income would become practice data. Core enforces this:
  `TestDataSetRules.FromRecord` throws for a non-test record, and sets read from disk that aren't
  marked as test data are skipped.
- Saving drops activity, notes, creator, staff name/overrides and case number. Starting a client
  from a set uses the new test client's name and today's date.
- Saving with an existing set's name replaces that set. Deleting a set leaves the test clients made from it.
- Saved sets are stored as one JSON file each in `_Fuel Intake Settings\test-data\`, next to the
  staff and vendor lists. They become shared whenever that folder does (see the open question above).
  Phase 2 will move them to a SharePoint list or library.

## Multiple staff on one intake

- Any staff member can open and edit any client. Each save logs who changed which fields
  (old → new, SSNs masked) in `intake.json` → `activity`; edits by the same person within
  15 minutes merge into one entry. The Review tab shows the history and flags edits by
  someone other than the creator.
- The assigned staff member's Staff-list details are copied into the file (`staff.staffSnapshot`),
  so forms print correctly on any computer; opening the file adds them to the local Staff list
  if missing.
- If intake.json changed on disk since it was opened (another computer saved), the app stops
  saving and tells the user to reopen, instead of overwriting.
- The Review tab's Activity list groups each uninterrupted run by one person on one day into a
  single item (time range, summary, net field changes, notes added/deleted). The saved log keeps
  every entry; grouping is display only (`ActivityLog.Group`).

## Notes

- Staff notes live in `intake.json` → `notes` (id, time, author, text). The Notes panel opens from the
  header and stays open across tabs. Anyone can delete a note (with a confirm); adding and deleting
  are logged in the activity history with the note text, so a deleted note is still traceable.
- Hover over a field (or put the cursor in it) and a small **+ note** button shows by its label; it opens
  the notes panel with a note about that field (`about` = tab, field key, label). The note's link switches
  tab, scrolls to the field and flashes it. Right-click is left alone (the normal copy/paste menu); the
  earlier right-click "Add note" menu was removed because it got in the way. Field keys come from the cascaded `FieldScope` (tab › section/card › label), so
  renaming a section or label breaks old links (they then just open the tab). Household references
  are by member number: removing a member shifts later members' links.
- A field with notes about it shows a small 📝 marker by its label (with a count when more than one).
  Clicking it opens the notes panel and highlights those notes. Matching is by tab + field key
  (`ActivityLog.NotesAbout`), so a note still finds its field if the label wording changes.

## Printing (phase 1c)

- Forms are Razor components in `FuelIntake.UI/Printing/Forms`, styled by `forms.css`
  (letter pages; `.landscape` pages use a named CSS page). Logo and CSS are embedded so the
  HTML is self-contained.
- `PacketRenderer` turns the chosen forms into one HTML document; `IPdfPrinter` prints it.
  Desktop: WebView2 `Page.printToPDF` with `preferCSSPageSize` (portrait + landscape in one PDF).
  Phase 2: a headless Chromium on the server can print the same HTML.
- Check layouts without Windows: DevHost `/print-html?sample=1&forms=FuelOrder,Access`, then print to
  PDF in Chromium (Playwright `page.pdf(prefer_css_page_size=True)`) — same engine as WebView2.
- Re-printing replaces the PDF of the same name; if it's open in a viewer, a "(2)" copy is saved.
- Consent forms are not drawn: they're copied from the Masters folder into new client folders.
- PDFs are made in a separate WebView2 browser with its own working folder
  (`%LOCALAPPDATA%\FuelIntake\WebView2-print`), started on the first save and reused. Sharing the main
  window's browser gave "The group or resource is not in the correct state" on the NEKCA laptop. If the
  print browser fails it's restarted once, then the main browser is tried. The forms are served to it
  from memory (no temp files). Failures are logged with their error code.

## Light / dark mode
- The round button at the right of the header cycles System (◐, follows Windows) → Light (☀) → Dark (☾).
  The choice is kept in WebView2's browser storage under %LOCALAPPDATA%, so new versions keep it.
- All app colours are CSS variables in `app.css`; `:root[data-theme="dark"]` overrides them.
  `fuelintake.js` sets `data-theme` before the first render. Printed forms (`forms.css`) and the
  print preview always stay black on white.

## Household last names
- Tab 2: new members start with the client's last name. A member whose last name differs (or is blank)
  gets a **Use "Smith"** link; the summary strip has **Use "Smith" for all N other members**, with
  **Undo** right after. (`HouseholdNames`)

## Correcting a client's name
- Fix the spelling on tab 1. Once it saves, a banner says the name doesn't match the folder and offers
  **Rename folder and files…**. The preview lists the folder (old → new) and every file whose name has
  the old name, each with a checkbox. "Not now" hides it until the client is closed.
- The old name is read from the folder name ("Last, First", "_TEST " kept for test clients), since tab 1
  already has the new one. Files match on the app's "J_Smith_…" start (initial follows the first name) and
  on the whole old first/last name standing alone (so "Al" never changes "all_forms"). A new name that's
  already taken gets " (2)"; nothing is overwritten. intake.json is never renamed. (`ClientRename`)
- The folder is renamed first; if Windows can't (a file is open, or a folder with the new name exists),
  nothing changes. Files that can't be renamed are skipped and listed. The rename is in the activity log
  (folder and each file, old → new); the app log records only counts, no names.
- The preview also lists household members (tab 2, member 2+) whose last name is the old spelling, ticked;
  their last names change with the rename and show in the activity as ordinary edits.

## Deleting a client
- Review tab → **Delete this client**: lists what's in the folder, then needs the client's last name
  typed to confirm. Real (non-test) clients get a reminder about record-keeping rules.
- The whole folder goes to the Windows Recycle Bin (SharePoint's recycle bin too, when synced), so it
  can be restored. Only folders directly inside the client files folder can be deleted, never `_Fuel
  Intake Settings`. The app log records that a folder was deleted, without the client's name.
- Saving never re-creates a deleted folder: someone else still editing that client gets a "not saved" message.

## Architecture rules

- Screens never call Windows-only features directly. Anything host-specific goes behind
  a Core interface: `IClientStore`, `IListSource`, `ICurrentUser`, `IFileOutput`.
- Core has no UI and no Windows code, and is covered by tests.
- `intake.json` carries a format version number; phase 2 must open phase 1 files unchanged.

## Privacy rules

- Client data is saved only to the client's SharePoint folder. Never to the desktop,
  email, logs, crash reports, this repo, or a personal machine.
- The Cover Sheet and GoEngage Data printouts contain SSNs and income: staff only,
  never uploaded to GoEngage.
- **Exception (Steve, 2026-12-02): GoEngage upload copies.** GoEngage's file picker can't easily reach the client's
  files (now in Azure, or deep in a synced folder), so Print tab → **Prepare for upload** copies the client's PDFs into
  `Documents\GoEngage Uploads for First Last` on the laptop. Kept as small as possible:
  - staff-only PDFs are never copied (`GoEngageUploads.IsStaffOnly`: the Cover Sheet + GoEngage Data packet,
    "All forms", custom selections with a staff-only form, which are now saved as `…_staff_only_forms_…`);
  - **Safely delete upload folder** removes the copies for good (not the Recycle Bin); the originals stay;
  - on start-up the app deletes upload folders made on an earlier day (a hidden `.fuelintake-upload` marker holds
    the day; folders without it, or not named "GoEngage Uploads for …", are never touched).
- Test data is clearly fake and loads only in test mode, never into a real client's file.

## Paper applications (scans → client)
- Decisions (Steve, Nov 23): recognition stays **on the laptop** (no cloud); staff may use the app's printed
  forms or the agency's existing forms; every field needs a staff tick before the client is made.
- Clients page → **New client from paper application** (between New client and Recently opened) →
  choose the scanned pages (PDF/JPG/PNG). A holding folder `_PENDING yyyyMMdd-HHmm xxxx` is made in the client
  files folder with copies of the scans and `import.json` (every field, its value, what the reader read, and
  who ticked it when). Holding folders show on the Clients page as **pending verification** (also in All
  clients) so any staff member can carry on later.
- Approval page (Screen.Verify): every field (client, benefits, each household member, income lines) with the
  scan beside it. Each needs **This is correct**, blank ones included ("left blank"); there is no check-all.
  Editing a value clears its tick. Values are checked by kind (date, money, SSN, phone, zip, list choice).
  **Create client** stays disabled until every field is ticked, nothing needs fixing and there's a name.
- Create: refuses if a client folder with that name already exists; builds intake.json from the confirmed
  values (`PaperImportRules.Build`), logs "Created from a paper application" with who checked how many fields,
  moves the scans into the new client folder, removes the holding folder, opens the Review tab.
  **Discard** sends the holding folder to the Recycle Bin.
- Scans are shown in the built-in viewer via a WebView2 virtual host (`clientfiles.fuelintake`) mapped to the
  client files folder (re-mapped when the folder changes).
- Reading (step 2): the first time an application is opened, the scans are read on the laptop with Windows'
  built-in text recognition (Windows.Data.Pdf renders PDF pages, Windows.Media.Ocr reads them; no install, nothing
  leaves the laptop). `ScanFieldReader` finds each field's printed label ("Last Name", "Date of Birth", "SSN", the
  income line names…) and takes the text to its right, else below, else above, then shapes it to the field
  (date, SSN, phone, zip, money, list choice). Values that don't look right are marked "Unsure reading".
  Only blank, unticked fields are filled, so **Read the scans again** never overwrites staff work.
  Pieces the reader splits on one row (table-style printouts like the GoEngage profile) are joined back first
  (`ScanFieldReader.Rows`); "Name: Smith, Jane" is split into last/first. Re-reading replaces earlier readings
  staff haven't changed or ticked. "What the reader saw" shows a copyable layout with letters → x and digits → 9
  (printed label words kept) so missed fields can be diagnosed without sharing client details.
  Works best on typed/printed forms and block capitals; cursive is hit and miss. Checkboxes aren't
  read yet.
- Household tables (2026-11-24, Steve: a 5-person test only gave 1 member): `ScanFieldReader.ReadHousehold` finds a
  row of column headings (NEKCA Intake page 1, GoEngage printout, short "Last / First / DOB / SSN" headings), including
  headings that wrap over several lines and sit centred in tall cells, read top to bottom. Each later row with a name
  is a person: row 1 is the client, the rest are added as members 2, 3… (never removed on re-reading). A table column
  wins over the label reader's guess for that field, and an empty cell clears such a guess (the "(Y/N)" under
  "Disabled" isn't an answer). The table ends at the certification/signature line or a big gap.
- Next: print blank forms with page codes and corner marks (known positions instead of label hunting),
  read ticked boxes by ink, map the agency's existing forms (need a blank copy of each).
- Known limit: two people editing the same pending application at the same moment: last save wins.

## Fuel Order email
- Review tab → **Email the Fuel Order to the vendor** → **Create email**. For a disconnect notice the same card is
  **Email the Electric Pledge to the electric company** (Steve, 2026-12-01: most electric companies take pledges another
  way, but some require email, so it's always offered): To = the provider's emails from the vendor list or the
  "Different contact for this pledge?" override on tab 5; attachment `{Initial}_{Last}_electric_pledge_{Date}.pdf`
  (newest saved, or printed now); wording under Agency settings → Electric Pledge email (`ElectricPledgeEmail`).
  To = the vendor's emails from the vendor list (or the vendor email override on tab 5); subject and message
  from Agency settings → Fuel Order email, with built-in defaults (`FuelOrderEmail.DefaultSubject/Body`;
  stored blank while unchanged, so a better default reaches everyone). {Placeholders} are filled from the file;
  a "Label: {Token}" line is dropped when that detail is blank; unknown {words} are left as typed.
- Attachment: the newest `{Initial}_{Last}_fuel_order_{Date}.pdf` in the client folder; if none (or staff tick
  "Make a new Fuel Order PDF") the Fuel Order form is printed and saved under that name first.
- The app never sends mail. Desktop opens classic Outlook (COM, no admin) with To, subject, the message above
  the user's signature, and the PDF attached, but only when OUTLOOK.EXE is really installed (App Paths in the
  registry) **and** the user has an Outlook mail profile (HKCU Office\16.0\Outlook\Profiles), and it hasn't failed
  on this computer before (`%LOCALAPPDATA%\FuelIntake\classic-outlook-unavailable.txt`; delete it to retry).
  On NEKCA laptops Office 2016 lists Outlook without it being set up, and asking for it via COM started the
  "installing Outlook 2016" Windows Installer prompt.
  Otherwise mailto: opens the default mail app, or **Use Outlook on the web** opens an OWA compose deep link;
  neither can attach, so File Explorer opens with the PDF selected (`/select,"path"`) to drag in.
- Test clients: To is left blank so practice data is never sent to a real vendor.

## Compliance standards
- Agency-wide standards (start: **Warmth**, **Crisis Fuel**) in `_Fuel Intake Settings\compliance.json`, so every
  staff member using that folder gets the same rules. Edited under Staff, vendors & settings → **Compliance 🔒**,
  which needs a passcode (PBKDF2-SHA256 hash + salt in the same file; first person sets it; unlocked until the
  app closes). It keeps casual edits out; it isn't real security (the file is editable). Phase 2: a SharePoint
  list with permissions.
- Each standard: name, description, linked grant sources, and **required** fields (the only rule for now).
  Any field can be required: the list comes from the intake record itself (`FieldCatalog`, ~220 fields; household
  fields apply to every member; member 1's name/DOB are exempt because they're the client fields; a required
  checkbox must be ticked).
- Which standard applies: the one picked on the Review tab (`application.complianceStandard`), else the one
  linked to the Fuel Order / Electric Pledge / invoice grant source (or named the same as it).
- A missing required field is an **error** on Review: "Required for Crisis Fuel: fill in …".

## Grant / funding sources
- Kept in Agency settings (`settings.json` → `grantSources`), edited under Staff, vendors & settings →
  Grant sources: name (what prints), optional code, used for Fuel and/or Electric, optional limit per
  assist, active, notes. Phase 2: a Microsoft List.
- The Fuel Order, invoice and Electric Pledge "Grant/funding source" fields become dropdowns of the
  active sources for that use (a text box until the agency has a list). The chosen source's code, limit
  and notes show under the field. Picking on the Fuel Order also fills the invoice when it was blank
  or matched the order.
- Review tab: warns when a source is missing (once a list exists), inactive, set up for the other kind
  of assistance, or when the total is over its limit; notes a typed source that isn't on the list.
- Open question for Steve: what else a grant source should carry (e.g. a default per crisis type, a
  season/date range, or a code printed on the forms).

## Business rules carried over from the workbook

Ported to `FuelIntake.Core` in phase 1a (data model, formatting, FPL, mappings, staff/vendor
lookups, packets, validation); print layouts are still in `reference/workbook/print_tabs.py`.

Small deliberate changes from the workbook:
- ACCESS income text joins amount and source with " - " only when both exist
  (the workbook could print a leading " - " when only a source was given).
- Member ages use the application date, or today when there is none (same as the workbook).
- The Staff list no longer rejects badly formatted phones; validation flags them instead.

- FPL % = monthly household income × 12 ÷ HHS poverty guideline for the household size
  (48 contiguous states). Sizes over 8 add the per-person amount. Guidelines are updated
  each January; the year's table must be editable without a new build.
- Crisis Fuel income limit: under 200% FPL (editable setting).
- Dropdown values match GoEngage exactly; paper checkboxes are derived from them:
  - Housing: Apartment, House, Mobile Home and similar → "Other"; homeless types →
    "Homeless/Temporary Shelter".
  - Occupation: combined values tick two boxes; Disabled, Paying job, Volunteer and
    similar tick none; N/A is excluded.
  - Disabled stays Y/N.
- Phone: stored as 10 digits; input accepts dashes, spaces, parentheses and stray line
  breaks; prints as (802) 555-0123. Leading zeros must survive.
- SSN: stored as text, padded to 9 digits, dashes optional on input; prints as 012-34-5678.
- Zip: 5 digits, text (leading zeros).
- The client's date of birth fills household member 1.
- The ACCESS non-income line comes from SNAP.
- Staff info comes from a Staff list (name, initials, phone, email); per-client overrides
  allowed. "Send invoice to" uses the staff contact, else an agency default.
- Vendor info comes from the "Fuel Team Vendor List" (SharePoint List on the
  3025 Crisis Fuel site). Columns used: Vender Name, Location, Contact Emails,
  Contact Phone Numbers, Fuel Offered, Minimum Delivery, Emergency Trip Fee,
  Preassure Test/Leak Check Fee, Notes (spellings as in the List).
  - A copy of the List (CSV export, Nov 2026) ships in `src/FuelIntake.Core/Data/` and seeds
    vendors.json when it's missing or empty. Staff update it with Settings → Vendors → import CSV.
  - Rows with no Vender Name are skipped (with a warning). The pressure-test fee exports as a Number:
    0 means "not set". 10-digit phones print as (802) 555-0123.
  - Fuel vendor dropdown: entries not offering only Electric.
  - Electric provider dropdown: entries whose Fuel Offered includes Electric.
  - Fuel Order: emails on contact line 1, phones on line 2. Electric Pledge the same.
- Client folders: `Last, First` (+ date), under the clients root folder.
- Packet file name example: `f_lastname_invoice_packet_mm_dd_yy`.

## Packets (from the workbook's Print Packets script)

- Cover Sheet + GoEngage Data (staff only)
- Intake Form Package
- Application Forms Pack (Fuel Order or Electric Pledge chosen by crisis type)
- All forms
- Custom selection

## Open questions

- Informal OK from supervisor / IT for phase 1, and personal-machine development with test data.
- Who co-owns the NEKCA GitHub organization.
- Read vendor/staff lists from SharePoint already in phase 1, or wait for phase 2.

## New client with a compliance standard; badges in the clients list (2026-11-23)

- The **New client** box has an optional *Compliance standard* dropdown (listed only when standards exist). The
  new record starts with `application.complianceStandard` set to the standard's name as spelled in settings
  (`ComplianceBadge.ForNewClient`); blank leaves it to the grant source. It also applies to test-data clients.
  Reopening an existing folder only fills the standard in if the record has none. Change it later on Review.
- The clients list (Recently opened and All clients) shows a badge per client (`ComplianceBadge.For`):
  solid = picked on Review/at creation; dashed = from the grant source; amber = picked name no longer in settings.
- Badges need each client's intake.json: `IntakeSession.BadgeAsync` reads them in the background (4 at a time),
  caches each record until its LastModified changes, and works the badge out from the *current* settings.
  The page waits up to 300 ms so short lists show badges with the list; longer lists fill in as they're read.
  Note: with OneDrive Files On-Demand, this downloads each (small) intake.json once.

## State form 201SF: Vermont Fuel Assistance Eligibility Review (2026-11-23)

- Steve supplied the blank form (DCF ESD-Form-201SF, rev 01/2024). Reference copy: `reference/forms/ESD-Form-201SF.pdf`.
- Print tab: form **201SF Eligibility Review (state form)** and pack **Vermont Fuel Assistance Eligibility Review (201SF)**
  (file `{Initial}_{Last}_201SF_{Date}`). Also part of "All forms".
- How it's drawn: the state's pages (fields removed) as 220 dpi images behind the values, which are placed at the
  PDF fields' positions. That fits the existing HTML → PDF printing (preview, Save PDF, Fuel Order email unchanged).
  The saved PDF isn't fillable; staff and the client finish it by hand.
- `reference/forms/make_201sf.py` regenerates `src/FuelIntake.UI/Printing/Form201SF/page1-3.png` and
  `src/FuelIntake.Core/Forms/Form201SFLayout.g.cs` (field positions). Run it when DCF issues a new revision, then
  check `Form201SF.cs`: it picks boxes by PDF field name, and several names in this PDF don't match their labels
  (the signature block especially, see the comments).
- Filled from the intake (Core `Form201SF.Fill`), only where the intake clearly answers:
  - p1: name, SSN, mailing address (physical + town if no separate mailing; both lines when they differ), phone;
    four household rows (name, SSN, DOB); Hispanic yes/no, Male/Female, single races. Relationship, citizenship
    and ID# are blank. A 5th+ person goes on a continuation sheet after page 3.
  - p2: own/rent (+ the Mortgage/Rent bill when renting), heat included in rent, house/mobile home/apartment,
    main fuel, rent based on income = Yes only with a housing benefit (voucher or HUD-VASH → Section 8, public
    housing, permanent supportive → Subsidized), fuel supplier name/phone/account, electric provider/account.
  - p3: Q14 Yes when someone's income source is Self-employment; Q15 table from the worksheet's monthly
    amounts (SSA + SSDI → Social Security, SSI, VA, Unemployment, Workers' Comp, Child Support + Alimony,
    Pension → Retirement, Other + its description) with the names of members who have that source; helper
    name/phone = assigned staff, agency = NEKCA. "No" answers are never assumed. Job pay rows are left blank.

## Issues shown on the fields; built-in 201SF compliance standard (2026-11-23)

- Each `ValidationIssue` may carry a `Path` (`client.zip`, `household[2].ssn`, `incomeExpenses.income.SSA`: the
  same keys as the compliance `FieldCatalog`). Issues about totals or several fields have none.
- Fields find their own path from `@bind-Value` (`FieldBase.ValueExpression` → `BoundPath` → `RecordPaths`, which maps
  every object of the open record to its path). Fields not bound that way pass `Path` (the income/expense cells).
- A field with an issue gets a coloured edge (error red, warning amber, info blue) and the issue's message under it
  (a typing problem like a short zip still shows first). Checkboxes get an outline and the message.
- New issues in `IntakeValidator`: always give the path when the issue is about one field.
- Built-in compliance standard **Vermont Fuel Assistance (201SF)** (`ComplianceSettings.Vermont201SF`): requires the
  intake fields the 201SF fills (names, DOBs, SSNs of everyone, address, phone, housing type, fuel type, fuel vendor
  and account, electric provider and account, staff). It's in the defaults for new settings; existing
  compliance.json files get it from Settings › Compliance (passcode) › "+ Add built-in". Not linked to a grant: pick
  it on the Review tab or when creating the client.

## Compliance tag colours (2026-11-23)

- Each compliance standard's tag in the clients list has its own colour, by its place in the settings list
  (`ComplianceBadge.ColorOf` → CSS `std-0`…`std-7`: blue, teal, brown, indigo, olive, cyan, green, rose; light and
  dark values in app.css). None match the list's other tags (TEST purple, pending amber, no intake grey). A 9th
  standard would reuse the 1st colour.
- Filled = picked for the client. Dashed outline + "· via grant" = not picked; applies because of the grant source on
  the order. Red "· not in settings" = the picked standard was removed. A key above the list says so.
- Reordering standards in Settings changes their colours.

## Staff dropdown and staff phones (2026-11-24)

- Bug: the Staff, fuel vendor and electric provider fields (dropdowns that also accept a typed name) used the
  browser's `<datalist>`, which only lists options matching what's already in the box. With a name filled in (e.g.
  the signed-in staff member, stamped on new clients) only that name showed, so newly added staff looked missing.
  `SelectBox` with `AllowOther` now uses the app's own picker listing every option, plus a last entry
  "Type a name not on the list…" that switches to a text box (Enter or leaving the box keeps it, Esc goes back).
- Staff phones are formatted "(802) 555-0123": `IntakeCalculations.StaffPhone` (forms, email, 201SF), the Settings
  staff table (on load, on leaving the box, on save) and the default invoice phone. Anything not 10 digits stays as typed.

## Crisis Fuel rules: reference and compliance checks (2026-11-24)

- Source: Vermont DCF Crisis Fuel Assistance Rules 3100–3113, effective 06/22/2024 (official PDF:
  https://outside.vermont.gov/dept/DCF/Shared%20Documents/ESD/Rules/3100-Crisis-Fuel.pdf). Steve supplied a scan
  (`reference/rules/`), which has only the even-numbered pages; the odd pages' content was taken from the official PDF.
- `Core/Rules/CrisisFuelRules.cs`: each rule (or part) with its citation, a plain-language summary (NEKCA's notes,
  not the rule text; the official PDF governs), the printed page, which fields it applies to (`ForField`, by record
  path), and the 3104(k)/(l) application windows. Update it when DCF revises the rules.
- The "?" rule help shows only when the client's compliance standard (picked, or from its grant source) uses the
  Crisis Fuel rules, i.e. has any Crisis Fuel check switched on (`ComplianceStandard.UsesCrisisFuelRules`). The
  Rules panel itself is always available from the header.
- Screens: a "?" beside every field a rule applies to (hover = the rule in plain words; click = the Rules panel at
  that rule). The header's **Rules** button toggles the panel (it shares the right side with Notes). Review-tab issues
- Screens: a "?" beside every field a rule applies to (hover = the rule in plain words; click = the Rules panel, on the left, at
  that rule). The header's **Rules** button toggles the panel; it can be open alongside Notes (on the right). Review-tab issues
  from a rule check have a "?" too. The panel links to the official PDF (opens in the browser).
- Compliance standards now have **rule checks** (`ComplianceChecks`, written in code; standards just tick them) as
  well as required fields. Crisis Fuel's defaults: every `cf-` check, and required SSNs for all members, electric
  provider + account, fuel type, crisis type, application date (3104(e), (m)). The fuel supplier + account is a check
  (not needed when the main heat is electric). Existing compliance.json files get them with Settings › Compliance ›
  Crisis Fuel › "Apply the Crisis Fuel rules (3100–3113)" (keeps anything already set).
- Checks and how strict they are: over 200% FPL, a second benefit at or under 185%, over 125 gallons of a liquid fuel,
  missing supplier/account → errors. Outside the application season, no seasonal fuel status at or under 185%,
  tank over 25% or no disconnect notice, no circumstances described, landlord verification, no referral → warnings.
  Verification due date (+5 days), life-threatening (18 h / 30 days), after hours, special trip → info.
- Not checkable from the intake (judgment or history): residency, citizenship, one application per request, crisis
  benefits already used this season (only the "second crisis" box), identity verification.

## Discarding a paper application: copies only, never the originals (2026-11-24)

- Steve: the originals must never be deleted; deleting the app's copies is fine.
- Picking scans always **copies** them into the holding folder (`LocalPendingImports.CreateAsync`); the app never
  writes to, moves or deletes the originals. Finishing moves the copies into the client's folder.
- Discard deletes import.json first (so it's no longer pending, right away), then sends the holding folder (the
  copies) to the Recycle Bin. `RemoveHoldingFolder` refuses anything but a "_PENDING …" folder directly in the client
  files folder.
- The verify page closes its scan preview before discarding: an open scan blocked the Recycle Bin move, which failed
  partway and left the application listed. If a copy is still open elsewhere, the next listing finishes the removal.

## Citizenship (2026-11-24)

- New per-member field **Citizenship / immigration status** (Household tab): U.S. citizen, Asylee, Legal immigrant,
  Refugee, Other (the 201SF's boxes; `ChoiceLists.Citizenship`). Stored as `household[n].citizenship`.
- 201SF: ticks the matching box per row (`Form201SF.CitizenshipBox` sorts each row's five boxes by position, since
  their field numbers aren't in page order); the continuation sheet shows it too. The built-in 201SF standard
  requires it (saved settings: tick it under Household in Settings › Compliance).
- Crisis Fuel: "?" links to 3102(c)(2); new check `cf-citizenship` warns when every member recorded is "Other".

## Extra input tabs per compliance standard; VT Eligibility Review tab (2026-11-24)

- Steve: the 201SF asks things the intake doesn't normally capture; they go on their own tab, and which extra tabs a
  client gets is set **in the compliance standard** (Settings › Compliance › each standard › "Extra input tabs").
- `ComplianceStandard.ExtraTabs` (ids from `InputTabs.All`); the client's effective standard decides the tabs
  (`InputTabs.For`). Unknown ids are ignored. One tab so far: `vt-201sf`, **VT Eligibility Review**, ticked on the
  built-in 201SF standard. Saved settings from before this keep their old standard, so tick it there once.
- The tab follows the form: page 1 (day/message phone, each member's relationship, immigration ID # when not a U.S.
  citizen), **all of page 2, questions 1–11 in order**, page 3 (two jobs with up to 5 pay dates each, self-employment,
  interest/dividends, adoption subsidy, rental income). Stored in `IntakeRecord.StateReview`.
- Page 2 questions the intake already answers are shown there too, editing the same fields: 8 (fuel type), 10
  (supplier, account #) and 11 (electric provider, account #) are tab 5's fields. Question 6 (type of housing) has its
  own answer, because tab 1's housing type mixes Own/Rent with House/Apartment; blank falls back to tab 1 when that
  says House, Mobile Home/Trailer or Apartment.
- An answer on the tab beats what the intake implies (living situation, heat payment, rent based on income,
  self-employment). "No" is only printed when answered; it's never assumed.
- The tab's fields are in the field catalog, so a standard can require any of them.

## Scannable forms and PaddleOCR (2026-11-24)

- Steve: the old reader was "really bad"; go with known answer boxes on the app's own forms plus PaddleOCR.
  Azure Document Intelligence is on the back burner (cloud). Fillable PDFs aren't an option: clients write by hand;
  staff at a computer use the app itself.
- **Forms clients fill in by hand**: Intake page 1, Intake page 2 and the Income/Expense Worksheet carry a solid
  0.15 in square near each corner (0.30 in in from the edges) and, beside the bottom-left one, a strip of ten cells
  coding the form and layout version (`ScanMarks`, printed by `Printing/ScanCode.razor`). Clients page →
  **Print blank forms for clients** saves "Blank application forms (for scanning).pdf" in `_Fuel Intake Settings`
  and opens it (blank copies leave totals, "VT" and the circled "Same" off: `PrintContext.Blank`).
- Answer boxes are tagged in the Razor forms (`data-scan` on `F`/`Ch` via `S`/`SV`, and on table cells) and measured by
  `reference/forms/make_scan_layout.js` into `src/FuelIntake.Core/Import/scan-forms.json` (embedded in Core).
  **After moving anything on those three forms, re-run the script, and bump `ScanForms.Version` if boxes moved**
  (old printouts then stop matching instead of being misread). Form codes: page 1 = 1, page 2 = 2, Income/Expense = 3;
  never reuse a code.
- Reading (`ScanFormReader`, Core, no packages): find the four squares (any way round: upside down or sideways
  works), map page inches to the scan (homography: skew, "fit to page" shrink, offset), read the code, then per box:
  ticks by ink just above the blank's line compared with the page's other blanks; writing boxes only when they
  have ink, cut out straightened, printed rules whited out, trimmed to the writing, and read as one line.
  Household rows with writing become members. A box's reading beats the label reader; an empty box clears a guess.
  Number boxes turn look-alike letters into digits ("o5819", "000.-12-34o1") but flag them.
- Engine (`PaddleText`, used by Desktop `PaddleScanReader`): RapidOcrNet 4.2.0 (Apache-2.0) runs PaddleOCR PP-OCRv5 Latin models with ONNX
  Runtime; the package copies the models into `models\v5` in the app folder. App-form boxes use recognition only
  (`TextRecognizer`, about 30 ms a box); other pages are read whole and go to the label/table readers. PDFs are
  rendered at 200 dpi. If the models can't load, Windows' text recognition is used as before.
- Checked end to end in the sandbox with Chromium-drawn fake handwriting (three handwriting fonts), scans turned
  0.6–1.4°, shrunk 2–4 %, one upside down, speckled and blurred: forms found every time, ticks exact, 39–45 of 45
  answers right. Real handwriting will do worse; every field still needs a tick.
- `src/FuelIntake.Scanning` (`PaddleText`, cross-platform) holds the PaddleOCR calls; `tests/FuelIntake.Scanning.Tests`
  runs real recognition in CI (a drawn app form and a drawn non-form page). The desktop's `PaddleScanReader` only
  turns PDFs and pictures into grey levels (Windows.Data.Pdf, BitmapDecoder). CI fails if the models, onnxruntime.dll
  or libSkiaSharp.dll are missing from the published folder.
- Next: test on real filled-in forms (staff, fake data); the occupation rows on page 2 aren't read yet.

## Experiment: Azure SQL instead of intake.json (2026-12-01)

- Steve asked to try the NEKCA CRM database as Fuel Intake's data source. It's an **experiment behind a switch**, not a
  cutover: without the switch nothing changes, and intake.json stays the default for everyone.
- Switch: `%LOCALAPPDATA%\FuelIntake\sql-experiment.json` on one laptop:
  `{ "connectionString": "...", "ssnKey": "<base64 of 32 random bytes>", "database": "DEV", "applySchema": true }`.
  Anything but `"database": "DEV"` is refused. The title bar then says "SQL experiment (DEV database, test clients only)".
  If the file is unusable or the database can't be reached at start-up, the app logs it and uses intake.json.
- **Only test clients** (`_TEST ` folders, `isTestData`, every SSN blank or starting 000) go to the database
  (`DevDataGuard`). Real clients are passed straight through to intake.json, so pointing the experiment at the team
  folder can't put real client data in DEV.
- Code: `src/FuelIntake.SqlStore` (`SqlClientStore` wraps the folder store, so client ids are still folder ids and
  printing, PDFs, scans, rename and delete work unchanged). Client folders stay in SharePoint for documents; the record
  moves to the database. A test client with an intake.json but no row opens from the file and moves on its first save.
- Tables (`Schema/001_crm_core.sql`, schema `crm`, applied once and recorded in `crm.SchemaVersion`), following the
  NEKCA CRM plan: `crm.Client` (searchable columns), `crm.HouseholdMember` (position 1 = client; SSN as AES-256-GCM
  ciphertext + last four), `crm.ProgramCase` (Program `CrisisFuel`, FolderName link, `Answers` = intake.json without
  SSNs, checked with `ISJSON`), `crm.AuditLog` (who viewed/created/saved/renamed/deleted; ids only, no client details).
  Delete is a soft delete (`DeletedAt`). If the CRM adopts these tables, the script should move to nekca-crm.
- SSN key: in the settings file, DEV only. PROD needs the key in Azure Key Vault (Always Encrypted, or held by the API).
- Sign-in: prefer `Authentication=Active Directory Interactive` in the connection string (Entra, no password on the
  laptop). The SQL login is for GitHub Actions only (repo secret).
- Tests: `tests/FuelIntake.SqlStore.Tests`. Database tests run when `FUELINTAKE_TEST_SQL` holds a SQL Server connection
  string; CI's Linux job `sql-experiment` starts a SQL Server 2022 container for them. Elsewhere they show as skipped.
- Not done yet: Staff/vendor/settings lists, test data sets and pending paper imports still use the folder; listing is
  still folder-driven (a database case without a folder isn't listed); no Azure firewall/Entra setup in the repo.

## Moving to the database: Part 1, records and lists (2026-12-01)

- Steve's direction: move client data and the app's lists to Azure SQL and stop relying on the synced SharePoint
  folder. A local intake.json backup is fine. Done in two parts: Part 1 here (records, lists, import), Part 2 (client
  list from the database, PDFs/scans in **Azure Blob Storage** with links in SQL, as Steve chose).
- Settings file: `%LOCALAPPDATA%\FuelIntake\sql-experiment.json` (one laptop), or else
  `_Fuel Intake Settings\database.json` in the client files folder (everyone using that folder: the switch-over).
  - `"database": "DEV"`: test clients only, `ssnKey` in the file.
  - `"database": "PROD"`: real clients only (test clients stay in intake.json), `ssnKeyVaultSecret` (the SSN key is read
    from Azure Key Vault with the staff member's Microsoft sign-in), and no password in the connection string. A PROD
    file with `ssnKey` or a password is refused.
  - `"useDatabaseLists": true`: staff, vendors, agency settings and compliance standards come from `crm.AppDocument`
    (same JSON as the files; missing lists read as the app's defaults). Test data sets stay in the folder.
- Rules: `DataGuard` (DEV: `_TEST ` folders, test data, SSNs 000…; PROD: real clients only, no test data).
- Import: Staff, vendors & settings → **Database** tab (only when a database is set up). Dry run first; then copies
  every client folder's intake.json that belongs in this database and any list the database doesn't have yet. Never
  overwrites, never deletes, leaves intake.json in place; safe to run again. Audited as `Import`; the log gets counts only.
  Problem clients are listed on screen with the reason.
- PROD has to be created by Steve (Entra-only, firewall to the office, backups, Defender, auditing) and approved by NEKCA IT
  before any real client is imported.

## Moving to the database: Part 2, no client folders (2026-12-01)

- With file storage set in the database settings file, clients have no folders: the client list, records and files
  all come from Azure. Without it, Part 1's behaviour is unchanged (records in SQL, files in the folder).
  - `"filesContainerUrl": "https://<account>.blob.core.windows.net/<container>"`: a private blob container, signed in
    with the staff member's Microsoft account (the same sign-in as Key Vault). PROD must use this.
  - `"filesConnectionString"` + `"filesContainer"`: DEV only (Azurite or a DEV account; it holds a key, so PROD refuses it).
  - No folders means the lists come from the database too (`useDatabaseLists` is implied).
- Client ids are `db:{CaseId}` (`ClientStorage.IsDatabaseClient`); names can change without changing the id. A new
  client gets its database rows straight away (empty answers until the first save). Clients that don't belong in this
  database (DEV: real clients; PROD: practice clients) stay in the folder on this computer, as before.
- Files: table `crm.Document` (schema 003) lists each client's files; the bytes are in blob storage as
  `{CaseId}/{DocumentId}`, never client names. Saving a file with an existing name replaces it in the list and keeps
  the earlier copy in storage. Opening or attaching downloads a temporary copy to `%LOCALAPPDATA%\FuelIntake\open-files`
  (cleared at every start); "Open files" shows copies of all the client's files. Audited as `FileSaved` / `FileOpened`.
- Delete is a soft delete (`DeletedAt`); files are kept. Rename changes the name and renames the listed files.
- Finished paper applications put their scans in storage instead of a folder.
- Backup: after every save on a computer, the latest record of that client is written to
  `%LOCALAPPDATA%\FuelIntake\backup\{CaseId}.intake.protected`, encrypted for that Windows user (DPAPI). No restore
  screen yet.
- Import (Database tab) in this mode also copies each folder's files (not intake.json, which has SSNs in clear), and
  folders without an intake.json (names and files). Each client is all or nothing: files are uploaded first, then the
  record and file list go in one transaction, so a failure leaves the client out and the next run tries it again.
  Subfolders aren't copied (listed as problems).
- Not done yet (Part 2b): templates copied into new real clients' folders, pending paper applications and saved test data
  sets still live in the folder; PROD settings built into the release once the Key Vault and storage names are known.

## PROD built in, off until switched on (2026-12-01)

- Steve created PROD: server `nekca-prod-server`, database `nekca_crm_prod`, Key Vault `nekca-prod-kv` with secret
  `fuel-ssn-key` (made with PowerShell on a NEKCA laptop; the vault firewall allows only the office IP), storage account
  `nekcaprodfiles` with container `client-files`, and the Entra group `Fuel Intake staff` (Key Vault Secrets User,
  Storage Blob Data Contributor, db_datareader + db_datawriter).
- These names are built into the app (`SqlExperimentSettings.Production`), but nothing uses them unless a settings file
  says `{ "use": "PROD" }`:
  - one laptop: `%LOCALAPPDATA%\FuelIntake\sql-experiment.json` (Steve first; add `"applySchema": true` for his first
    start, as a database admin, to create the tables);
  - everyone on switch-over day: `_Fuel Intake Settings\database.json` in the team folder.
- Once a laptop is on PROD, real clients it creates or saves go to PROD. Real data waits for the DEV dry run and a
  written OK from NEKCA IT or Steve's supervisor.

## One remembered Microsoft sign-in (2026-12-01)

- Before: the database driver signed in on its own, Key Vault and storage shared another sign-in, and nothing was
  remembered, so each start opened several browser sign-ins back to back.
- Now (`SignIn.UseRemembered`, desktop only): all three use one sign-in. The database driver's "Active Directory
  Interactive" is routed to it (`SqlAuthenticationProvider`). Tokens are kept in the Windows credential cache (encrypted
  for that Windows user); which account it was is kept in `%LOCALAPPDATA%\FuelIntake\signin-account.json` (no secrets).
  Later starts are silent until Microsoft asks again. Delete that file to sign in as someone else.

## Expedited Seasonal Fuel (2026-12-02)

- Steve: an "expedited seasonal fuel" layer: the state's **Expedited Seasonal Fuel Request** cover form (Rev 11/15-Final)
  plus the 201SF, emailed to the state. Its own compliance standard; one PDF; state email addresses in Settings.
- Built-in standard **Expedited Seasonal Fuel** (`ComplianceSettings.ExpeditedSeasonalFuel()`): the 201SF standard's
  required fields plus `expedited.districtOffice` and `expedited.sfStatus`; extra tabs **Expedited Seasonal Fuel**
  and **VT Eligibility Review**. In the defaults; saved settings add it in Settings → Compliance
  (**+ Add built-in: Expedited Seasonal Fuel**).
- The cover form is redrawn (`Printing/Forms/ExpeditedSeasonalFuelForm.razor`) to match the state's Word file
  (`reference/forms/Expedited_SF_Request_Form_26-27.docx`, half-inch margins): TO district office (picked on the
  tab), From = staff, CAP / Office Location / FAX from Settings, PHONE = staff phone, DATE = today, Applicant's name
  and SS# (member 1), the SF status boxes, the note, the "For your consideration by" box (left for the worker to
  sign and date) and the Collaborative Processing Notes.
- Settings → Agency settings → **State of Vermont**: CAP name (default NEKCA), office location, office fax, the list
  of state contacts (name + email addresses, e.g. each ESD district office), and the email's subject/message.
- The tab's **Create email**: To = the picked office's addresses; one PDF
  `{Initial}_{Last}_expedited_seasonal_fuel_{Date}.pdf` = the cover, plus the 201SF when the status is
  "201SF Attached". The SSN is only on the cover in the PDF, never in the message. Print tab pack: "Expedited
  Seasonal Fuel Request (state cover + 201SF)". Forms print in `FormId` order, so the cover's id comes before the 201SF's.

## Adding PDF documents to a client (2026-12-02)

- Steve: a way to upload more PDF documents to a client. Print tab → **Client documents** lists the client's PDFs
  (Open each) and **Add PDF documents…** picks one or more PDFs on this computer (`IFilePicker.PickPdfsAsync`) and saves
  copies with the client's files through `IFileOutput.SaveAsync` (folder or database), so they also show in the
  GoEngage upload list.
- `ClientDocuments`: only real PDFs ("%PDF-" header), up to 50 MB each; never replaces a file already there (saving
  does replace, so the name gets " (2)", " (3)"…; characters Windows doesn't allow become "_"). Originals untouched.

## GoEngage upload packs (2026-12-02)

- Steve: Prepare for upload should group and name the PDFs the way the supervisor wants, like the print packets, as a
  saved setting for everyone. The supervisor's checklist ("GoEngage upload: scan and combine into these 4 PDF packets"):
  Intake Form Package `f_lastname_signed_intake_mm_dd_yy` (GoEngage intake printout; paper intake only if backup used),
  Consent Forms Pack `f_lastname_fa_consent_forms_26/27` (NEKCA Consent, Partners Release, 3SquaresVT Release, Stmt of
  Understanding), Application Forms Pack `f_lastname_fuel_assistance_mm_dd_yy` (Application, ACCESS, Income/Expense,
  extra docs, Fuel Order/Pledge), Invoice Packet `f_lastname_invoice_packet_mm_dd_yy` (vendor invoice, signed GoEngage
  profile, Fuel Order, signed page if profile unsigned).
- `AgencySettings.UploadPacks` (`UploadPack`: name, "contains" text, file name pattern, document keywords, "extra
  docs" flag, forms made fresh, Fuel Order/Pledge flag); defaults = those four (`UploadPacks.Nekca()`), so settings saved
  before keep working. Edited under Settings → Agency settings → GoEngage upload packs. An empty list = the old
  behaviour (copy the client's PDFs one by one). `{Season}` = "26-27" (a season starts in July; "/" can't be in a
  file name).
- Print tab: a grid of the client's (non-staff-only) PDFs × packs, ticked from each pack's words (the "extra docs"
  pack takes what matches nothing); staff change ticks or leave a pack out. Each pack = its documents (by name) then
  its fresh forms, combined with PDFsharp 6.2 (MIT, `src/FuelIntake.Pdf`, tests in `tests/FuelIntake.Pdf.Tests`) and
  saved under its file name in the upload folder. A document that can't be combined (password-protected, not
  really a PDF) goes in the folder on its own, with a note.

## Application status (2026-12-02)

- Steve: a status for each application, shown while it's open and in the clients list; the list of statuses is
  editable like staff and vendors. `ApplicationSection.Status`; agency-wide `AgencySettings.Statuses` (Settings →
  **Statuses** tab: add, rename, reorder, remove; starting list `ApplicationStatuses.Defaults()`). Picked in the header
  next to the client's name; a coloured badge in the clients list (`StatusBadge`, colour by place in the list).
  A status removed from the list stays on the applications that have it, shown as "… · not in the list".

## Deleting client documents (2026-12-02)

- Steve: a way to delete client documents. Print tab → **Client documents**: each PDF has **Delete** with an inline
  "Yes, delete / Cancel". PDFs only (`ClientDocuments.CanDelete`), never `intake.json`.
- Deleting can always be undone: folder clients' files go to the Windows Recycle Bin; database clients' files are taken
  off the list (`crm.Document.DeletedAt`) but the blob stays in storage, audited as `FileDeleted`. The name can be reused.
- Each deletion is an entry in the client's history ("deleted a document", with the file name).

## To-dos (2026-12-02)

- Steve: to-dos on an application, part of notes, with a prominent notice while it's open and a badge in the list.
  A to-do is a `StaffNote` with `IsTodo` (+ optional `Due`, and `DoneAt`/`DoneBy` once finished). Notes panel: tick
  **To-do** (optional due date) before adding; open to-dos are pinned at the top with a tick box; done ones stay in
  the notes, struck through, with who finished them. Adding, finishing and reopening are logged in the history.
- Open to-dos show in a banner at the top of every application tab (overdue first, in red; **Done** on each), as a
  count on the header's Notes button, and as a "⚑ 2 to-dos" badge in the clients list (red with "· 1 overdue").
  `TodoSummary` (Core) does the counting; overdue = due date before today.

## Blank paperwork (2026-12-03)

- Steve: print a full pack of blank paperwork, with no information or with the current staff member's details, chosen
  the same way as a client's pack. Header (no client open) → **Blank paperwork**, also linked from "New client from paper
  application". Same pack list and form ticks as the Print tab (shared `PacketPicker`); **Filled in**: nothing, or a
  staff member from the Staff list (defaults to the signed-in person): their name, initials, phone and email go where
  the forms ask. The agency's own details (CAP name, office, fax, invoice contact) print as on any copy.
- Printed from `BlankPaperwork.Record(staff)` with `PrintContext.Blank`: no dates, totals, ticks or worked-out values.
  The Cover Sheet's GoEngage file names show how to name them (`F_Last_signed_intake_mm_dd_yy`); the GoEngage Data sheet
  gets 8 empty household rows to write in. The Application Forms Pack adds the Fuel Order (tick the Electric Pledge too).
- Saved to `_Fuel Intake Settings\Blank forms\` in the team folder (anyone can reprint), named
  `blank_<pack>` or `blank_<pack>_<initials>`, and opened to print.
- Print tab **Preview** was "not working": it opened at the very bottom of the tab, below Client documents and the
  GoEngage upload. It now opens right under the buttons and scrolls into view (same on Blank paperwork).

## ACCESS tab (2026-12-03)

- Steve: ACCESS Verification input was spread across the app; centralize it. Tab **6 · ACCESS** (after Fuel &
  Electric, before Review) has everything the ACCESS form (3104(e)) prints, in the form's order: per member SSN,
  disabled, income and source, income verified date ("prints as" shown); SNAP and its verified date; Seasonal Fuel
  status, amount and date granted; fuel type, service address, vendor and account, electric provider and account;
  ACCESS notes and staff initials. Members past 4 are shown faded (the form has 4 rows).
- Same answers as the other tabs (one value, two places), nothing moved: SSN/income stay on Household, SNAP on Client,
  status on Application, the rest on Fuel & Electric. Those tabs point to the ACCESS tab.
- Top of the tab: **Still blank on the form** (`AccessVerification.StillBlank`, Core: hints, not errors; only asks
  for SNAP/Seasonal Fuel details when they apply) and **Preview the ACCESS form**.

## Phone and WiFi entered separately (2026-12-03)

- Steve: on Income & Expenses, separate phone and WiFi; add them together for the form. Entry lines `Phone` and
  `Internet` ("WiFi/Internet", new key); the worksheet still prints one **Phone/WIFI** line with their sum
  (`IncomeExpenseCatalog.Printed`). Totals count both. Older files keep their combined amount under `Phone`.

## More than one income per member (2026-12-03)

- Steve: a person can have more than one income and source, added together as a total. The first income stays in
  `incomePerMonth` / `incomeSource` / `incomeSourceOther` (older files, scanning, the paper import and compliance rules
  unchanged); more go in `household[n].moreIncomes` (amount, source, sourceOther). **+ Add another income** on the
  Household and ACCESS tabs (`MemberIncomeFields`), with the member's total.
- Totals everywhere: Intake page 1 and GoEngage Data print the member's total and all sources ("Employment, Social
  Security Retirement (SSA)"); the household income column total adds everyone's incomes; ACCESS prints the total and
  each part; the 201SF looks at every source (self-employment, unearned income names). Extra incomes are validated
  like the first (no negatives, "Other" needs saying what it is).

## Client files folder in Documents (2026-12-03)

- Steve: client PDFs are too deep to reach from file pickers (GoEngage, PDFCraft, others). Database clients' copies
  were in %LOCALAPPDATA%\FuelIntake\open-files\<case id>, wiped at every start.
- Now each client gets `Documents\Fuel Intake Files\<Last, First>` (`ClientFilesFolder`), filled with copies of
  their PDFs by **Client files** (header) / **Open client files folder** (Print tab). **Copy path** next to each
  document copies its path there (paste into any picker's File name box). The Fuel Intake Files folder is pinned to
  Quick Access once per person (`pintohome`, no admin).
- Copies only. A hidden manifest per folder (client id, last opened, SHA-256 of each copy) lets the app tell its own
  untouched copies from PDFs saved there by another program (**new**) or copies someone changed (**changed**). Those
  are listed on the Print tab with **Add to client's files** (a changed copy is added as "name (2)", never over the
  original). Saving or adding a PDF in the app puts its copy there too; copies of deleted files are removed.
- Folders not opened for 3 days are cleared at start-up, except ones holding a PDF not added yet. Two clients with the
  same name get "(2)"; a renamed client's folder is renamed. Folders without the manifest are never touched.
- Steve chose to combine with the GoEngage upload: **Prepare for upload** now fills
  `Fuel Intake Files\<client>\GoEngage upload` (older "GoEngage Uploads for …" folders are still cleaned up).
- Same privacy exception as the upload folders (Documents, Steve's call). If Documents is redirected to OneDrive the
  copies sync there too.

## Single-form PDFs named after the form; screen errors no longer close the app (2026-12-03)

- Steve: if only one form is selected, name the PDF after it. `PacketCatalog.CustomPattern` gives
  `{Initial}_{Last}_<form>_{Date}` for one form (`FileSlug`: fuel_order, access_verification, income_expense…;
  staff-only ones keep cover_sheet / goengage_data so the GoEngage upload keeps them back). The name follows the
  selection while it's one the tab made (`AutoNamePatterns`); a typed name is kept. Blank paperwork the same
  (`blank_fuel_order`).
- Steve: the app crashed saving a Fuel-Order-only PDF with a custom name. Cause not found from the code (the save is
  wrapped); any error inside a screen used to shut the desktop app down. Now `ScreenErrorBoundary` shows the error in
  place with "Try again" and writes it to the app log (`IAppLog`, desktop: the daily log in
  %LOCALAPPDATA%\FuelIntake\logs). The "Open <file>" links after saving were unguarded; now they show a message.

## Signed copies replace unsigned PDFs (2026-12-04)

- Steve: clients sign many printed pages, which voids the unsigned PDFs, so clients end up with signed and unsigned
  packs. Decisions: the client signs Intake pages 1–2, the Application, the Income/Expense Worksheet and the 201SF,
  **not** ACCESS, the Fuel Order or the Pledge (`Signing.NeedsSignature`); signed scans usually come back a whole packet
  at a time; unsigned copies can simply be deleted (the app can print them again).
- Print tab → **Forms to sign**: **Save the forms to sign** saves the Intake Form Package and the Application Forms
  Pack (+ the 201SF when the client has the 201SF tab) as separate PDFs (the GoEngage upload packets expect them
  apart) and opens them to print. Any saved PDF with forms to sign is recorded in `IntakeRecord.Signatures` (file,
  forms, pages, printed by/at) and shows **waiting for signatures** (here and in Client documents).
- **Add the signed copy…** on a waiting PDF: pick the scan; the page count is compared with what was printed (more:
  "blank backs?", fewer: "missing a page?", with "Use it anyway"). The scan then takes the PDF's place under the same
  name (so the GoEngage packets use it), the unsigned version is gone, the history says "Added a signed copy", and the
  document shows **signed**. Saving over a signed copy is refused. Upload to GoEngage warns while copies are missing.
- `Signatures` is bookkeeping: not a field change in the history, not a compliance field. `IPdfMerger.PageCountAsync`.
- Next (agreed): page codes on every printed page so a mixed or single-form signed scan can be sorted page by page;
  the consent forms (NEKCA Consent, Partners Release, 3SquaresVT, Statement of Understanding) once Steve sends the PDFs.

## Page codes: signed pages back in place, page by page (2026-12-04)

- Steve: page codes for mixed or single-form signed scans, and printing only the forms the client signs.
- `PageCodes`: pages of Intake 1–2, the Application and the Income/Expense Worksheet get the scan forms' four corner
  squares plus a 24-cell strip along the bottom edge (x 2.30in, the scan forms' own 10-cell code ends at 2.05in):
  form (4 bits; numbers fixed in `PageCodes.Numbers`, never renumber), page in the form (3), printout id (10, new
  for every saved PDF), CRC-5. Any single misread cell or an upside-down read is rejected; the reader tries the page
  each way round. Checked end to end: forms rendered by the app, printed to PDF by Chromium, rasterised with tilt,
  shrink, blur and speckle (one upside down, one sideways): every coded page read, no uncoded page misread.
- **Not on the 201SF**: its corners hold the state's logo, OnBase barcode and footer. Signed 201SF pages are placed
  by hand on the review screen; **Mark signed** settles a PDF whose other pages need no signature.
- Saving a PDF records its printout id and page map (`SignatureRecord.PrintId`, `PageMap`, one entry per `.sheet`,
  kept only if it matches the PDF's page count). **Print only the pages to sign** saves the packets (not opened) and
  opens a print-only PDF of just the signature forms carrying their packets' codes (`IPrintFiles`: desktop temp folder
  %LOCALAPPDATA%\FuelIntake\to-print, emptied at start-up; never kept with the client).
- **Add signed pages…**: one scan; Windows renders its pages (`IPdfPageImages`, 150 dpi), each page's code is read,
  blank pages (double-sided scanning) skipped, and `SignedPages.Plan` matches pages to the same form/page of the same
  printout. A review shows each page as a thumbnail (`GrayPng`) with where it goes; unread or other-printout pages
  can be placed by hand or left out. Applying rebuilds each PDF (`IPdfMerger.ComposeAsync`: signed scan pages in,
  the rest kept) under the same name; partly signed PDFs show what's still to come; fully signed ones show **signed**.
  The whole-packet path from #74 stays (**Whole signed packet…**).

## Waiting for the database to wake up (2026-12-04)

- Steve: when the app starts and the database isn't ready, wait and retry without closing and reopening, and tell
  staff what's happening. (Azure SQL serverless pauses when idle; the first connection fails with 40613 until it
  has resumed, usually under a minute.)
- Every database connection opens through `SqlConnections.OpenAsync`: "waking up" errors (40613 and Azure's other
  retry-later numbers) and network ones (timeouts, server not found, refused/dropped) become Core's
  `StorageUnavailableException` (`WakingUp` / `Unreachable`), with a plain message; other SQL errors stay as they are.
- `StorageWait` (UI) runs a load and, while the database is unavailable, retries by itself (5, 5, 10, 10, 15, 15,
  then every 30 s; gives up after 5 min) with a countdown, a spinner and **Try now** (`StorageWaitNotice`). Used at
  start-up (the lists) and for the client list (the database can pause during the day too). Giving up shows "Couldn't
  reach the database" with Try again (not the folder picker, which doesn't apply). Slow loads show a hint after 4 s.
- Applying the schema at start-up (DEV only) no longer switches the app off the database when it's asleep.


## Vendor list linked to the Microsoft List (2026-12-04)

- Steve: "add the ability [to] set the List address for the fuel vendors, just like we have done for the call log, make
  it so editing the fuel vendors list in app also edits the Microsoft List."
- **Settings → Vendors → Microsoft List**: site address (pasting the List's own address also fills in the List name),
  List name (default "Fuel Team Vendor List"), sign-in options, **Test connection** (who signed in, which vendor columns
  were found, how many rows) and **Save List settings**. Same settings and sign-in as NEKCA CRM's call log List
  (Microsoft Graph Command Line Tools by default, or NEKCA's own app registration). Unlike the CRM, the settings are part
  of the agency settings (shared by everyone), because anyone saving the vendor list should update the List; each person
  signs in with their own Microsoft account once (remembered in %LOCALAPPDATA%\FuelIntake\microsoft-list-account.json,
  tokens in the Windows credential cache) and needs edit rights on the List.
- When linked, **Save vendor list** also changes the List: vendors added → rows added, edited → rows changed, removed →
  rows deleted (asked first, naming them). Rows someone added in Lists that the app never had are never deleted; the
  save says how many there are, and **Load from the List** (replaces the editor's list, like the CSV import) brings them in.
- Matching: each vendor remembers its List row (`listItemId`), so a rename changes the same row; vendors without one (a
  CSV import, older lists) are matched by "Name - Location". Columns are found by the names people see (the CSV import's
  names). Fuel Offered goes as the List's choices; a value that isn't one of them is left out of the List and reported.
  Several emails/phones go one per line. The pressure test fee goes as a number.
- The app's save always stands. The List is checked before saving: if it can't be reached, nothing is saved until staff
  pick Try again / Save in the app only / Cancel. If one row is refused, the others are still done and the message names it.

## "Forms the client signs" pack and signature badges (2026-12-04)

- Steve: a pack in the print pack picker that selects only the forms that need signing, and badges (like "staff only")
  for forms the client signs and forms staff sign.
- Pack **Forms the client signs**: Intake p.1, Intake p.2, Application, Income/Expense, plus the 201SF when the client has
  the 201SF tab (always, for blank paperwork). File name `{Initial}_{Last}_forms_to_sign_{Date}`; it can be uploaded to GoEngage.
- Badges in "Forms in this PDF" (Print tab and Blank paperwork), from the workbook cover sheet's checklist:
  - **client signs** (`Signing.ClientSigns`): Intake p.1, Intake p.2, Application, Income/Expense, 201SF.
  - **staff signs** (`Signing.StaffSigns`): Intake p.1, Intake p.2, Application, ACCESS (staff initials),
    Income/Expense, Fuel Order, Electric Pledge, Expedited Seasonal Fuel cover ("Signed by CF Worker"), and the 201SF
    (Steve, Dec 4: staff sign the 201SF).

## crm.Client is shared with NEKCA CRM contacts (2026-12-05)

- Steve (Dec 4): one contacts table with a kind. NEKCA CRM saves callers, landlords, vendors and partner agencies as
  `crm.Client` rows; Fuel Intake clients are the same rows with Kind `Client`.
- Script `004_contacts.sql` adds `Kind` (Client / Landlord / Vendor / Partner / Other, default Client),
  `Organization`, an index on `Phone`, and `crm.ClientStaffGroup` (which staff groups a contact belongs to).
- crm.* schema changes stay in this repo (Steve: yes); NEKCA CRM only reads and writes the rows. The CRM never stores
  or shows SSNs: front desk sees name, phone and address only.
- Next: Fuel Intake opens or starts a Crisis Fuel application for a given client id, prefilled from `crm.Client`, so the
  CRM can do "Start fuel application" in one click.

## De-identified copy of PROD into DEV (2026-12-05)

Steve (Dec 4): keep DEV and PROD both, test the whole system on DEV with realistic cases, never with real data.

- **Settings > Database > "Copy PROD cases to DEV, with made-up details"**. Shown while the app is on PROD. It writes
  to the built-in DEV database (the one the switch below uses), or to `%LOCALAPPDATA%\FuelIntake\dev-copy.json` if
  that file exists (optional override). It brings DEV's tables up to date before copying. Dry run first.
- Each PROD application becomes a `_TEST ...` client in DEV. `Deidentify` (FuelIntake.Core) works from an **allow
  list**: choices, amounts, towns/zips and program dates are kept; names, SSNs (000-), phones (802-555-01xx), emails,
  street addresses, birth dates (moved up to 6 months), case numbers, account numbers and employers are made up;
  everything else typed in (descriptions, other names, the circumstance) is left out. Notes, change history, signature
  records and files are never copied. A form field added later is left out of the copy until it's added to the allow
  list (a test fails to remind whoever adds it).
- Real SSNs are never decrypted (the copy doesn't use PROD's Key Vault key). Nothing in PROD changes, apart from the
  usual "View" audit rows for reading each case. The copy refuses a target whose name contains "prod".
- The same PROD case always gives the same made-up client, so running it again only adds new cases.
- Not copied yet: NEKCA CRM contacts that aren't Fuel Intake clients (landlords, vendors), and call log data.

## Opening a NEKCA CRM client's application (2026-12-05)

Step 2 of "one click from a call to a fuel application" (Steve, Dec 4).

- NEKCA CRM opens `nekca-fuel-intake://client/{crm.Client id}`. Fuel Intake registers that link for the signed-in
  Windows user (HKEY_CURRENT_USER, no admin) every time it starts. `FuelIntake.exe --client {id}` does the same.
  When Fuel Intake is already open, the new copy hands the id over (a named pipe only that Windows user can reach) and closes.
- Fuel Intake opens the client's live Crisis Fuel case. When there isn't one, it starts one for that same crm.Client
  row (no second client row), named "Last, First" like any client ("_TEST " in DEV, " (2)" for a second person with
  the same name), filled in from the client record (name, birth date, phone, email, address), and saves it at once.
- Refused, with a message at the top of the app: not a client (landlord, vendor...), deleted, unknown, or the wrong kind
  of data for the database (DEV test clients only, PROD real clients only).
- Only when clients are kept in the database without folders (PROD is). Household and SSNs are filled in on the
  application as usual; the CRM never has them.
## Consent forms (2026-12-04)

- Steve supplied photos of the four consent forms signed with every application. They're redrawn as app forms (wording as
  printed, including the forms' own spellings like "Fmailies", "Counites", "reveiving"), in packet order after the
  Income/Expense Worksheet:
  - **NEKCA Consent for Release** (`NekcaConsent`): participant name, DOB, dates (application date); "Self and Family",
    "NEKCA Outreach" preprinted; the expiry condition is left for staff to write. Client and staff sign.
  - **Community Partners Release** (`PartnersRelease`, Feb 22 2022): client name twice, date. Client signs (and initials
    any agency not to share with).
  - **ESD Release to 3SquaresVT** (`ThreeSquaresRelease`): client name, DOB, organization (Settings → CAP name), printed
    name, date. Client signs; copy to client.
  - **Statement of Understanding, ESD 204NST** (`StatementOfUnderstanding`): applicant name, dates, CAP name/location.
    Applicant and Crisis Fuel rep sign; copy to client.
- Pack **Consent forms**; they're also in **Forms the client signs** and in "Print forms to sign" (`Signing.SignaturePacks`).
- They carry page codes (form numbers 5–8; never renumber), so signed scans go back page by page.
- File names contain consent / release / understanding / 3squares, so the GoEngage upload puts them in the
  "Consent Forms Pack".

## Cover Sheet and GoEngage Data dropped (2026-12-04)

- Steve: "the cover sheet and GoEngage data forms can go away, we don't need them anymore."
- Removed: both forms, their pack ("Cover Sheet + GoEngage Data"), the "staff only" form badge and warning. `FormId` no
  longer has `CoverSheet` / `GoEngageData` (forms are saved by name; upload packs naming them just skip them).
- Kept: the GoEngage upload still never copies older `cover_sheet`, `goengage_data`, `staff_only_forms` and `all_forms`
  PDFs (they hold SSNs and income). "All forms" stays out of uploads.
- The Print tab and Blank paperwork start on `PacketCatalog.DefaultPack` (Application Forms Pack), not a pack number.

## Forms tab (new, beside Print) (2026-12-04)

- Steve: redo the print screen as a "Forms" tab, without removing Print yet. Every form is its own card with a preview
  and its name; a signed form shows the saved signed copy, not the app's version; staff click forms (and documents) to
  pick them, then print or save one PDF. Answers: signed scans are split into one file per form (yes); the client's
  documents are cards too (yes); the PDF is in packet order (drag-to-reorder maybe later); blank forms stay on Blank paperwork.
- Cards (`FormSheets.Build`), in packet order; the 201SF and Expedited SF cover only when the client has their tabs:
  - **made fresh every time**: forms nobody signs (ACCESS, Fuel Order, Pledge…);
  - **needs client signature** → **waiting for signatures** once printed for signing → **signed** once the signed copy is in.
  - A signed card shows the signed copy's first page and uses it in the PDF. If the answers changed since that copy was
    printed (`FormSheets.Fingerprint`, a hash of the form's text), the card says so; "Use a fresh copy to re-sign" prints
    a new unsigned one instead (and the form is waiting again).
  - Older packets signed on the Print tab still count: their pages for that form are used.
- Quick pick buttons (Intake, Application pack, Consent forms, Everything the client signs, Everything staff sign, All
  signatures, 201SF, Expedited SF) just pick
  cards. The file name follows the picks (a pack's name when they're exactly a pack) until staff type one.
- Packs **Forms staff sign** (`PacketCatalog.StaffSignatures`) and **Every form with a signature** (`AllSignatures`), Steve
  Dec 4: the Fuel Order or Pledge for the crisis, and the 201SF when the client has it. Also on the Print tab's pack list.
- **Print** opens a print-only PDF (not kept); **Save PDF** saves it among the client's files. Either way, fresh copies of
  forms the client signs are recorded as printed for signing (`IntakeRecord.FormPrintouts`, with the page codes' id).
- **Add signed scan…**: a whole packet, one form, or a mixed stack. Pages are matched by page code (`FormSheets.Match`),
  blank backs skipped, others placed by hand (the 201SF). The scan is saved as it came, and each form's signed pages
  become their own PDF, `{Initial}_{Last}_{form}_signed_{Date}.pdf` (`IntakeRecord.SignedForms`); a page without a
  signature line that wasn't scanned comes from a fresh copy.

## TODO

- **Vendors removed from the list (Steve, 2026-12-02, to decide later).** An application stores the vendor (and
  electric provider) by name. If that vendor is later removed from the vendor list, the application keeps the name,
  but nothing looks it up any more: tab 5 says "Not on the vendor list: contact details won't fill in", the Fuel
  Order / Pledge print without the vendor's phone, email and address, and the Fuel Order email needs the address typed
  on tab 5.
  **Decided (Steve, 2026-12-02), to build later: inactive vendors.** Removing a vendor that an application still uses
  doesn't delete it: it stays in the vendor list marked **Inactive**, isn't offered in the pickers for new picks, and
  is still found (contact details fill in, forms print, the email works) for the applications that use it. Once no
  application uses it, it can be removed for good.

## One-click DEV / PROD switch (2026-12-05)

Steve: "I dont like the idea of having to run scripts to be able to point to dev ... This flip should be stupid easy."

- **Settings > Database > Which database: PROD / DEV.** Pick one, confirm, and the app saves the choice for this
  computer and restarts itself on the other database. It writes `{ "use": "DEV" }` or `{ "use": "PROD" }` to
  `%LOCALAPPDATA%\FuelIntake\sql-experiment.json`; a hand-written file there is kept once as
  `sql-experiment.before-switch.json`. Nobody edits JSON or runs scripts.
- The header always shows which: an orange **DEV · test data** badge with a striped header and orange line on DEV, a
  quiet **PROD** badge on PROD. Clicking it opens Settings > Database (when no client is open).
- Built-in DEV (`SqlExperimentSettings.Development`): nekca_client on nekca-client-server, Microsoft sign-in (no
  password), lists from the database, no client folders. DEV applies the app's schema updates at every start (a failure
  there is logged and the app still opens). The test SSN key is made on first use in `%LOCALAPPDATA%\FuelIntake\dev-ssn-key.txt`;
  a test SSN saved with another key reads as blank. DEV has no Azure storage: test clients' files are kept in
  `%LOCALAPPDATA%\FuelIntake\dev-files` (names are ids, never client names).
- PROD is unchanged: built in, Entra only, Key Vault key, PROD storage. The switch is also offered when the database
  couldn't start, so a computer can always switch back.
- Preview: `FUELINTAKE_FAKE_DB=DEV` (or `PROD`) shows the badge and switch (switching just flips it).

