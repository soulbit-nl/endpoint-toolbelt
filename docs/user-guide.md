# Endpoint Toolbelt user guide

This guide is for you if you use a work PC and something does not work as it should. You do
not need any technical knowledge. It describes version 1.2.0.

## What Endpoint Toolbelt is

Endpoint Toolbelt is an app on your work PC that helps when work apps, sign-in, the network or
Windows Update give trouble. It does three things:

- It **checks** your PC and tells you in plain words whether something is wrong.
- It **fixes** common problems with a small set of safe repairs. You can run them yourself,
  without administrator rights.
- It **hands over** to your IT support when it cannot fix something: it copies the details
  they need, or makes a support package with logs.

Your organization installed the app on your PC.

## Open the app

1. Open the **Start** menu.
2. Type **Endpoint Toolbelt**.
3. Select **Endpoint Toolbelt**.

The window opens on **Home** and checks your PC right away. That takes a few seconds.

The window has three tabs at the top:

- **Home**: how your PC is doing, and the one thing to do next.
- **Choose a problem**: pick what goes wrong, and the app checks that.
- **For IT support**: every tool in one place. The few that are for IT support only have an
  **IT** mark; their page says "Use it when IT support asks."

At the bottom of the window you find the version and **About** (with the publisher's logo). To close the window, use the
close button at the top right. If your organization set one, **Home** shows how to reach your IT support, as a text or a link, under
**Need a person?**.

When a newer version of Endpoint Toolbelt exists, a small notice at start-up says it once per new
version, with a link to the **Product page** with the download and the release notes; your IT department usually brings
the new version to your PC. **✕** closes it. **About**
names the newer version too, and **Check now** there looks at once: it names the newer version,
with a link to the **Product page**, or says you have the newest one. About also names your IT support, where the app keeps its run logs, and what the version check asks. The check box **Check for new versions at start-up** in **About**
switches the look at start-up off and on; off, the app does not look by itself. The installer's
first screen has the same check box for the whole PC.

### On a large screen

The window opens small and stays exactly as it is at that size. When you make it wide, for example
maximized on a large monitor, the pages with a list use the extra room: the list stays on the left
and what you chose in it shows on the right, each side scrolling on its own.

- **Home**: the status and every health check on the left. Click a check (or press Enter or Space
  on it) to see what it means and its fix on the right, above **Something not working?** and
  **Need a person?**.
- **Check my apps**: the app list on the left, the chosen app's state, next step and technical
  details on the right.
- **For IT support**: the search, the groups and a group's tools on the left; the chosen tool's page
  on the right, or the report, the support package and the recent runs while no tool is chosen.
- **Analyze disk space**: Folders on the left and the treemap on the right, both showing the
  folder you chose; **Largest files** and **File types** stay tabs on the left. This also applies in
  its own window when that window is wide.

Choosing in a list keeps the keyboard focus in the list; press Tab to go on to the details. The
change happens at about 1300 units of width (the app counts in units that already include your
display scale), so a laptop at 150 % stays one column. Opening **View details** makes the page area
narrower and can bring back the one column. **Choose a problem** and the other pages keep their one
column at every size. **Analyze disk space** always fills the height of the window.

## Check how your PC is doing

![Home when no problem was found](images/home-ok.png)

**Home** shows one clear status as its title. For example:

- "No problems found in these checks"
- "Your PC needs a restart"
- "Nothing for you to do right now"

The title names a problem only when you can do something about it now: restart, try again, test
the connection, install an app again from Company Portal, or check an app again after your own
step. A work app that only waits for its next attempt, or that only your IT support can fix, does
not become the title. Then Home says "Nothing for you to do right now", and the **Device health**
card shows a calm line such as "2 work apps need attention · **Review**" ("1 other work app" when
an app is the title). **Review** opens the list of your apps with each one's next step. When the
app check itself could not run through, the same line says so, for example "The app check did not
finish · **Review**". The same holds for a health check that only your IT
support can fix, such as configuration profiles or Windows Hello on a PC that cannot use it: it
stays in the health count, not in the title.

When something is wrong and you can act, a word above the title says how serious it is:

- **WARNING**: something is not right yet, but you can usually keep working.
- **PROBLEM**: something does not work and needs a step.

The word is always written out, so you never have to go by colour alone.

![Home with a problem](images/home-problem.png)

Under the status you see:

- **One short line** that explains what was found.
- **One next step**, as a button, when there is something you can do. For example **Retry work
  apps and settings**.
- **Check this PC again**. It runs the checks again. It changes nothing on your PC. Use it after
  you fixed something yourself, for example after a restart.
- **Check my apps**. It checks your work apps and shows each one's next step. It changes
  nothing. When an app needs attention, the same link reads **Review affected apps**.

### Analyze disk space

On Home, select **Analyze disk space**; in **For IT support** it is a tool of **Network &
storage** too (**Open the analysis**), and **Back** returns to where you opened it. If your
organization switched it off, neither place offers it. The page opens in the window; **Open in its own
window** moves it into a larger window of its own, and closing that window brings it back with
its results. Choose a local drive and select **Scan** (or press Enter). Sizes are the space each
file takes on the drive, as File Explorer's "Size on disk".

To scan one folder instead of the whole drive, choose one of your own folders in the same list
(your profile, OneDrive, Documents, Desktop, Downloads and the folders you scanned before), or
type its path: as you type, the list offers the folders in the folder you typed, as File
Explorer's address bar does. After a scan, select a folder in **Folders** or **Map** and choose
**Scan this folder only** to read it again on its own, for instance after cleaning it up. A
folder scan is quicker, and its shares are of the folder's own size. A folder that belongs to
another person, and anything in it, cannot be scanned this way, also not through a link; such
a folder inside a folder scan shows its name and the size the service measures. A path
that passes a junction or symbolic link is not scanned: type the folder's own path.

On a device where Windows does not let the app read the list of user profiles or the profile
storage settings, the app cannot tell which folders belong to other people. **Analyze disk
space** then lists the drives but scans nothing, and says so; your IT support can check the access to
that list.

- **Folders** shows the drive as a tree, the largest folder first, with each folder's size.
  The files directly in a folder are one row of their own. The tree fills in while the scan
  runs: the folders appear as they are found and their sizes grow, about once a second, the
  largest first as they are at that moment. A folder whose size still grows is marked
  *counting…*. You can open folders and select one while it scans; they stay open and selected
  when the scan ends and the tree shows the final sizes. **Largest files**, **File types** and
  **Map** fill in while the scan runs too: the view you look at shows what is counted so far
  (the lists about once a second, the treemap about every 1.5 seconds), and at the end the same
  rows show the final result. Until a view has something to show, the card says the scan is
  counting. While the pointer is on the treemap it is not redrawn, so a block does not move from
  under the pointer; the size line above the map then says it waits, and the map is redrawn as
  soon as the pointer leaves it.
- **Largest files** lists the 1,000 largest files with their folders. A long folder path is
  shortened in the middle (the drive, "…" and the last folders); point at a row for the full
  path. In a narrow window the folder is the line below the file's name. Select a file and the
  treemap shows the folder it is in, with the file's block in a darker grey and outlined; the
  keyboard focus stays in the list.
- **File types** groups the files by extension, with their count and share of the used space.
  Select a type and the treemap shows the blocks of the largest files of that type in a darker
  grey, outlined, and dims every other block. Only the 1,000 largest files can be matched to a
  type: the block of a folder's smaller files holds files of several types and cannot be split,
  so it is dimmed too. Screen readers say "chosen" or "not this type" with a block's name. In
  high contrast the blocks have no fill: the blocks of the chosen type have a thick border, the
  others a thin one. Selecting no type, going to Folders or Largest files, or selecting a file's
  block on the treemap brings back the normal colours (a selected file's block is then the one outlined, and
  File types lets go of its type, so you can select it again).
- **Map** shows each folder as a block in proportion to its size; select a block (or press
  Tab to reach it and Enter) to go into that folder and **Up** to go back. The folders shown
  take the map's colours from the largest down, in every folder you go into, so the folders next
  to each other always differ. Each file of a folder that is among the 1,000 largest files is a
  grey block of its own with its name and size; the folder's other files are one grey block,
  such as **120 smaller files**. Select a file's block and it is outlined, and **Show in File
  Explorer** shows that file, as in Largest files; while Largest files is shown beside the map,
  the list selects the same file. Going to another folder on the map, or to Folders, removes the
  outline. While the scan runs, a folder's files are one block (**N files**): the largest files
  are known when the scan ends. In a narrow window the treemap is a tab of its own: opened from
  Largest files or File types, it keeps the file or type you selected there, until you go to
  another of those tabs. Folders you cannot open and the space the
  scan could not put in a folder (Windows' own space, and folders not measured yet) are grey
  stripes; while the scan runs, the drive's used space not counted yet is one striped tile,
  **Not counted yet**, that shrinks as the folders' blocks grow. Sizes the service measures
  appear in the tree and the map as they come in. **Folders** and **Map** show one folder:
  the treemap opens at the folder you chose in Folders, and a folder you go into on the treemap is
  the one chosen in Folders.

The scan reads as fast as the drive allows, which can make the PC slow while it runs. Turn on
**Light scan: takes longer, keeps your PC quick to use** before or during a scan: the scan then reads at
a low priority with fewer readers and takes longer, and the PC stays usable. The service also
measures the folders you cannot open at a lower priority, from the next few folders on. The choice holds
until you close the app.

The scan reads the drive with your own Windows permissions and changes nothing. A folder you
cannot open, such as another person's profile on a shared device, the profile storage of
FSLogix or a system folder, shows a lock and its name only. The Toolbelt service then measures
those folders and returns their size, never what is in them, so you see where the space goes
without seeing anyone else's files. The sizes come in a few folders at a time while the results
are already on screen; **Stop** ends the measurement too, and the folders not measured yet
show without a size. A folder the service could measure only in part shows "in part": its size
is at least what is shown, and when nothing could be counted in it, its size is unknown. The
shares and the file counts are worked out again as the sizes come in; a folder's tooltip tells the
files read apart from the files the service only counted. Links (junctions and symbolic links) are not followed, so
nothing is counted twice; OneDrive files count at the space they take on this device.

The percentages are shares of the used space, or of the folder you opened. Select a column header
to sort a list by name, folder, date or size. Each file shows when it last changed and what kind of
file it is; files that belong to Windows itself, such as the page file, say so: do not delete them.
The map's striped part is space that was not measured yet or that Windows uses itself; its legend
says which. On the types list, **Show the files of this type** lists only those files.

Select a folder or file and choose **Open in File Explorer** (or **Show in File Explorer** for a file) to look at it there; any cleanup
is yours to do in File Explorer. **Export HTML** saves a page to your Downloads folder. It opens
with an overview on one screen: free, used and total space, one bar of the largest folders at the
top of the drive, the ten folders that hold the most space and the ten largest files. Below it,
tabs show the folder tree (three levels, smaller folders counted in one "other" line), the
largest files grouped by folder, the file types and a map; a line says what the scan could not
read. The page shows when the scan ran and when you exported it, and says so when the service was
still measuring: it is the scan at the moment of the export, and sizes that arrive while it is made
are taken in right after. If the page could not be saved, **Export HTML** can be used again at once.
Printed, the tabs follow each other. The page holds the names of your own folders and
files: share it only with your IT support. Use
**Scan again** to read the drive or folder again.

### See every check

Under **Device health** the app counts the checks, for example "All 10 checks OK." or "1
warning, 9 OK.", and says when they last ran.

![All health checks](images/health-all.png)

Select **Show all** to open **Device health** on its own, with every check on one line each.
**Check this PC again** there runs the checks again, so you can see a fixed check turn OK, and
**Back** returns to Home. Each line has a plain name, such as
"Work app installer", "Connection to work services" or "Restart", and its state written out: OK,
WARNING or PROBLEM. Click a line, or press Enter or Space on it, to open it. It then shows
what the check means and what was found.

When a check has a fix, its line has a link that starts that fix. The link asks you to confirm
first, just like the fix's own button. When there is no fix, the line says "Contact your IT
support."

### When the app says a restart is waiting

Below the checks, Home says when your PC last started, for example "This PC: restarted 12 days ago". After
a week or longer it adds "no restart for over a week", and while Windows waits for a restart it
adds "a restart is waiting".

This is a signal only. The app never restarts your PC. Save your work and restart when it suits
you, unless your organization tells you otherwise.

## Choose your problem

![Choose a problem](images/choose-problem.png)

On **Home**, under **Something not working?**, you see the four most common problems. Select
**More problems** for all of them, or open the **Choose a problem** tab.

Each problem first **checks** and **changes nothing** until you choose a step. The problems are:

| Problem | What the app does |
|---|---|
| An app from Company Portal won't install | Shows your work apps and what happened with each one, with one next step per app. |
| Teams or Office keeps asking me to sign in | Checks your work account, the clock and the connection to the sign-in service. |
| No internet, or work apps can't connect | Checks whether your PC reaches the work services it needs. |
| An Office app closes right after it opens | Starts Word, Excel, Outlook (classic) or PowerPoint in safe mode. Shown only when one of them is installed. |
| OneDrive doesn't sync | Explains how to resume a paused OneDrive, and offers **Reset OneDrive**. |
| My device is blocked or 'not compliant' | Checks the settings your organization usually requires, such as BitLocker and Defender. |
| Windows Update keeps failing | Finds out why Windows does not update, and names one next step. |
| A window is off the screen | Brings back a window you cannot see. See [Bring a window back onto your screen](#bring-a-window-back-onto-your-screen). |

A problem page with checks shows them and says when everything looks fine. What to do is under
**Try this** or **Try these, in this order**; for an Office app that closes, choose that app. A
long repair, such as Repair Windows Update, has a group of its own, **With IT support**: use it
when IT support asks.
Each tool's button says what it does, for example **Check connections** or **Reset OneDrive**.
Select **Back** to return to where you came from: Home when you chose the problem on Home, or
the list on **Choose a problem**.

### Fix an app that won't install

![An app that won't install](images/problem-app.png)

1. Select **An app from Company Portal won't install**.
2. The app reads what was recorded for each of your work apps. This changes nothing.
3. Under **Apps that need attention** the first three apps each have one line: their name and
   their state. The line under the title says when the apps were read, for example "Checked at
   12:07".
4. Select an app. It opens on its own: what happened, the next step and its buttons.
   **Show technical details** shows the recorded state, the IDs and the last detection run.
   Select **Back** to return to the list you chose it from: the apps that need attention, all
   apps, or your search with what you typed, at the same place in the list.
5. **Show all** opens a list of every app: the ones that need attention first, then the
   installed ones and the rest. Select **Back** to return.

The next step depends on what happened. For example:

- **Open in Company Portal**: the app is available to you and not installed ("Not installed
  (available)"). Install it from Company Portal.
- **Retry work apps and settings**: your PC asks again for its work apps and settings, and tries
  every failed app again. Select **Why?** first if you want to know more. This affects more than
  one app.
- **Copy details for IT**: the problem needs your IT support, for example because the app
  installs but is not found afterwards. When Windows PowerShell refused to run one of the app's
  scripts, for example because the script is not signed, the app says "the detection script was
  blocked" or "the requirement script was blocked" ("a script of this app was blocked" when the
  Intune logs no longer say which), and the copied details tell IT what to change. An app whose
  requirement script was blocked is not "not meant for this device": Intune only counts it so.
- A restart, free disk space or another app that must come first: the app says so.

Office is in this list too, as **Microsoft 365 Apps**. When its installation could not finish
because Word, Excel or another Office app was open, the app asks you to close them; Intune then
tries again by itself. Office shows as one row, also when Intune sent it more than once. When Office
is installed and works, but another installation of it from Intune that adds nothing new failed, the row says "installed"
and offers Copy details for IT in case your IT support asks: you need not do anything. When Office is
installed but Intune sent its installation again and your PC answered with an error, the app says
so and asks you to copy the details for IT: nothing on your PC fixes that.

After you took a step, the app shows the app as "awaiting evidence". Wait a few minutes, then
select **Check this app again**. An app that installs but is not found afterwards stays as it was:
no step on your PC fixes it, only a fix of the app in Intune by your IT support. The app only says "App installed" when there is new proof that
the app is installed, and "App removed" when there is new proof that an app your IT support
assigned for removal is gone. It never takes "no error" as success.

Under the title the page says when it checked and how free disk space and a pending restart are
("Checked at 14:06 · Free disk space OK · Restart OK"; select it to see those checks). Below that
are its buttons, always in view:

- **Retry work apps and settings**: tries every failed app again. Select **Why?** to read what it
  does first.
- **Reload the app list**: reads the app list again.
- **My app is not in this list**: explains what it means when an app you need is not on your PC
  at all.

### Find an app in the list

![Searching the app list](images/apps-search.png)

When your PC has six or more work apps, you can search them.

1. Select **Find another app**, or press **Ctrl+F** on this page. In the list of every app and
   when no app needs attention, **Search apps** is already there.
2. Type part of the app's name.
3. The list shows the apps that match, with a line such as "2 apps of 40 found."
4. Press **Enter** to select the first app found.

The search looks through every app, also the ones that are already installed or have nothing to
do. Press **Esc** to clear the search, and **Esc** again to close it.

An app that reads **No longer assigned to you** or **No longer assigned to this device** is one
your organization no longer sends to this PC. The app may still be installed, and nothing needs to
be done. If you still need it, use **Copy details for IT** and send it to your IT support.

Such apps are not counted among your work apps. In the full list they wait at the bottom, in a
group called **No longer assigned** with their number, which stays closed until you open it
(click it, or press **Space** when it has the focus). The search finds them too and lists them
with the other matches.

### Start an Office app in safe mode

1. Select **An Office app closes right after it opens**.
2. Next to your app, for example **Start Word in safe mode**, select **Start Word**.
3. If the app is already open, the Toolbelt asks you to save your work and close it yourself. It
   never closes it for you.
4. The app starts without add-ins and with default settings, for this start only.
5. Try to open a document. Then answer **Could you open a document?** with **Yes**, **No** or
   **Not tried**.

Your answer helps IT support: if it works in safe mode, the cause is often an add-in or a
setting. If it also fails in safe mode, Office may need a repair.

### Check a blocked or 'not compliant' device

The app shows what your PC itself can see, such as BitLocker, Defender, the firewall and the
Windows version. Each setting that is off gets one step, for you or for IT support.

The app cannot see whether your organization says your PC meets its requirements. Company Portal
shows that. Open Company Portal and use **Check status** there.

## Run a repair

Most repairs work the same way.

### 1. Confirm

![A confirmation](images/confirm.png)

A repair that changes something asks first. The question says what will happen and what it
closes or changes. Sometimes it adds a warning, for example that your connection drops for a
moment.

- Select the button that names the repair to go ahead.
- Select **Cancel** to stop. Nothing changes.

### 2. Wait

The status below the page shows that the repair is running, with a progress bar. Some repairs
take seconds, others longer. The tool's own page tells you the typical time when it is a minute
or more. You can keep the window open while you wait.

You do not have to wait to use another tool. Start it, and the repair that was running goes on
in the background. The bottom line of the window, next to **About**, then shows how many of your
runs go on and how many results wait, for example "● 2 running · 1 result". Select it (or press
Enter or Space on it) to open the list of your runs above it. Each line there names the tool and
how it stands ("running, 3 min", then "ended: OK", "ended: needs a look" or "ended: it did not work"). Select **Show** to
follow it in the status again, or **Show result** to read its result and details; the line then
goes away. **Esc** or a click elsewhere closes the list. You can have up to three of these runs at once. A tool that is running
already cannot start a second time, and a tool that would clash with a running action (yours,
or one that someone else signed in to the device or your IT support runs) is unavailable for a
while; pointing at it says why. While a tool that works in the window itself (such as the
connection check or the compliance check) is busy, the checks and repairs that need nothing else
of the window can still start; they go straight into that list. Analyze disk space's scan
never stops you from using another tool. If a run ends while the window is closed, the next time
you open it (within a day) the list offers its result, with when the run started: only the newest
run of each tool, and only when it needs a look or did not work. A run that ended OK goes to
**All runs** instead, and a result you have shown is not offered again.

### 3. Read the result

![A result](images/result.png)

When the repair ends, the status shows the result in one word (OK, WARNING or PROBLEM) and the
name of the repair, for example "OK Sync clock · View details". Point at it to read the whole
line. INFO means the repair ran and Intune holds the sync back for a while; Windows sends it
again by itself, so nothing is needed. The app then checks your PC again and says, for example, "Clock: now OK".

- Select **View details** for the whole result, the steps the repair took and what it changed.
  A repair that changed nothing says so in one line: "Nothing on this device was changed."
  **✕** at the top of the details closes them; the app stays open. A long explanation on a result
  shows one sentence per line.
- **Technical log** in the details is a log reader for IT support: one row per entry with its time,
  its type (STEP, INFO, WARNING, ERROR, PROBLEM, OK, FINDING, CHANGE, APP) and its first line;
  warnings, errors and changes have a tinted row. **All**, **Warnings and errors**, **Findings** and
  **Changes** show those entries with their count, the search box finds a word in every line of an
  entry (Esc empties it), and the entry you select is shown in full below the list, with a
  finding's next step and the text for IT support. **Open in a window** shows the log in a larger
  window of its own beside the app, which follows the run while it goes on. **Open log as text file** still
  opens the whole log as text, in the program that opens `.log` files on the device (the log
  viewer when there is no other).
- A check that only reads (Check Defender blocks, Check Windows Update, Check Microsoft
  connections, Check compliance settings) says its answer in a sentence below the result, for
  example what Microsoft Defender blocked. **View details** shows it in full.
- **Check Defender blocks** reads the last 14 days but is about now: it warns only when Microsoft
  Defender blocked or detected something in the last 3 days, and says when ("Microsoft Defender
  blocked something today at 19:12."). Older ones leave the result OK and are counted ("Nothing
  blocked or detected in the last 3 days · 2 earlier blocks or detections in the last 14 days in the details."). The
  details show **Last 3 days** first, then **Earlier (up to 14 days)**, each with its time.
- On a problem page the app may ask **Does it work now?** Answer **Yes**, **Not yet** or **Not
  tried**. Your answer goes into Copy details for IT.
- When the result tells you to contact IT support, it also says how.
- After the app check (and after **Retry work apps and settings**), **Show my apps** next to
  **View details** opens the list of apps that need attention, also when you are on another page.
  When the apps that need attention need nothing from you now (IT support has to help, the app is
  only offered in Company Portal, or they wait for their next try), the line is calm and has no
  result word, for example "1 work app needs attention. Nothing for you to do now."; it shows
  WARNING only when an app needs a step from you, such as a retry or a restart. **Recent runs** on
  For IT support then says "Nothing for you to do" for that run too.

Some repairs can only run once in a while, and there is a limit on how many repairs you can run
in an hour. When you reach a limit, the app says so and nothing is changed. Try again later;
**View details** says when a repair that runs only once in a while can run again.

## Send the details to IT support

You do not have to describe technical details yourself. The app writes them for you.

### Copy details for IT

**Copy details for IT** is on **Home**, on every problem page and in **View details**. It copies
a short text for your IT support: what was checked or what ran, the outcome, the next step and a
few facts about your PC, such as when it last restarted and how it is connected to the network.
It leaves out your name and your PC's name.

1. Select **Copy details for IT**.
2. The status line says "Copied. Paste it (Ctrl+V) into your message to IT support."
3. Open your email, chat or ticket for IT support.
4. Press **Ctrl+V** to paste the text, and add in your own words what you were doing.
5. Send it the way your organization asks: **Contact IT** or the text under **Need a person?** on
   **Home**, or the way you normally reach IT support.

### Create a support package

When IT support asks for logs, create a support package.

1. Select **Create support package**. You find it on **Home** under **Need a person?**, on **My
   problem is not listed** and in **For IT support**.
2. Wait while the app collects the logs.
3. The status says "Support package saved to your Downloads folder." File Explorer opens with the
   file selected.
4. Attach the file to your message to IT support, or share it the way they ask.

The file is named after the day, year first: `Toolbelt_20261116.zip` for a package made on
November 16, 2026. A second package on the same day is `Toolbelt_20261116-1.zip`, a third
`Toolbelt_20261116-2.zip`, and so on.

The package holds logs and the state of your PC that IT support needs to find the cause. It
stays on your PC until you send it.

## Bring a window back onto your screen

An app is on the taskbar but you cannot see its window. This often happens after you undock a
laptop or unplug a monitor.

![The window list](images/window-list.png)

1. Select **A window is off the screen** on **Choose a problem**.
2. The app lists the windows that are off the screen, under **Off the screen**. Select **Show
   the other windows** if yours is not there. When no window is off the screen, every open
   window is listed at once.
3. Select the window you cannot see, or **Bring back** on its row. It comes back at once. A
   row that says **Can't move** belongs to an app with extra rights (an app that runs as
   administrator, or an accessibility tool such as the On-Screen Keyboard): Windows lets no app
   move it, so use that app's own button or its taskbar button.

Only that window moves. It comes back onto a screen that is connected now, at its own size when
that fits. A window that is already fully on your screen is not moved, only brought to the front.
If Windows does not let it come to the front, the result says so: the window may still be behind
other windows, and its button on the taskbar brings it forward.

If the list is out of date, select **Refresh the window list** above the list. Go back to leave
without moving anything.

## When your problem is not listed

When none of the problems fits, select **My problem is not listed**, the last row on
**Choose a problem** ("Contact IT support with this PC's details, or a zip file with technical logs").

The page says: "Contact your IT support and tell them in your own words what goes wrong." It
shows **Contact IT** when your organization set a support link, or how to reach them otherwise.

Then it lists what IT support may ask you to do, each with its own button:

- **Copy details for IT**: copies your PC's facts and checks, to paste into your message.
- **Create support package**: collects logs, when they ask for logs.
- **Open For IT support**: opens every tool of the app. Run only the tool they name.

Contact IT support first in these cases too:

- The app says "Contact your IT support." for a check.
- A repair ended with PROBLEM and gave no step for you.
- You are not sure what a repair does. Ask first; **Cancel** never changes anything.

## Use For IT support

**For IT support** holds every tool of the app, in seven groups: Apps, Sign-in, Microsoft 365,
Windows, Defender & security, Network & storage, and Logs. It also has **View device report**, **Support package**,
**Report as text** and your three most recent runs (**All runs** opens the folder with every run).
**View device report** first runs the checks that only read (your apps,
Windows Update, Microsoft Defender, the Microsoft connections and the compliance settings), then
saves the device report with their results and all your work apps as one web page in your
Downloads folder, to send to your IT support when they ask for it. The page looks like the disk
space page: an overview of what needs attention on top, and a tab for each part.

**Retry work apps and settings** is the first tool of **Apps**, so you can start it at once. Its
page says in one sentence how your work apps stood at the last read since you opened the app, for
example "2 of 14 work apps need attention (Contoso Agent, Contoso VPN), read today
09:12.", and **Show the apps** opens the full list with each app's next step.

Most tools are also offered on **Choose a problem**, for the problem they help with. A few are
for IT support only: they have an **IT** mark, and their page says "Use it when IT support asks.",
for example during a phone call. A tool you open from a problem page says "Suggested for:" and that problem. To find a tool, type a word in **Search tools**, such as "clock" or
"BitLocker", and press **Enter** to open the first one found.

Each tool shows how its last run ended on the line below its name when it ran in the last 24
hours, for example "OK · today 18:38" or "WARNING · yesterday 19:03"; a run that found nothing
to repair reads OK. An older run shows nothing there, because its result may no longer be true;
**Recent runs** still lists it. Point at the line to see the full date and time.

## What Endpoint Toolbelt never does

- **It never gives you administrator rights.** A small service on your PC does the work that needs
  more rights. It only runs a fixed set of repairs, and only with the confirmation each one needs.
- **It never runs anything outside its own repairs.** You cannot use it to install software or
  change other settings.
- **It never restarts your PC.** It only tells you when a restart is waiting.
- **It never closes an app without asking.** When a repair needs an app closed, it names the app
  and waits for your answer.
- **It never changes your organization's policies.** When a policy holds something back, such as
  a Windows update, the app says so and names who can change it.
- **It sends no data about you or your PC.** Once a day it looks on the publisher's website
  whether a newer version exists (unless that is switched off); that site sees your internet
  address and the time, as every website does. IT support only sees what you send them.

## Keyboard shortcuts

You can use the whole app with the keyboard. Press **Tab** to move between buttons and links, and
**Enter** or **Space** to select one.

| Keys | What they do |
|---|---|
| Alt+M | Open Home |
| Alt+P | Open Choose a problem |
| Alt+F | Open For IT support |
| Alt+E | Check this PC again |
| Alt+A | Check my apps (Review affected apps when an app needs attention) |
| Alt+I | Check this app again |
| Alt+R | Retry work apps and settings, on the app page |
| Alt+B, Alt+Left or Backspace | Back |
| Alt+D | View details |
| Alt+Y | Show my apps, next to View details after the app check |
| Alt+T | Copy details for IT, in View details |
| Alt+K | Support package, in For IT support |
| Alt+H, Ctrl+F or Ctrl+K | Search tools, in For IT support |
| Ctrl+F | Search apps, on the app page when the search is shown |
| Enter | In a search box: open or select the first result |
| Esc | Clear the search box |
| Alt+F4 | Close the app (Windows closes the window) |

Underlined letters on buttons show more Alt keys. Hold **Alt** to see them.

## Change how the app looks

The app follows your Windows settings:

- **Dark mode**: when Windows uses the dark app mode, the app is dark too.
- **High contrast**: the app uses your high contrast colours. The small figure in the top right
  is hidden then.
- **Animations**: when Windows animation effects are off, nothing in the app moves. A click on
  the mascot then changes its pose for a moment, without movement (a smile, a wink, a heart or a
  look aside).

![Home in dark mode](images/home-dark.png)

The small figure in the top right of every page only decorates. It shows the mood of the page,
but all information is always in the text. While **Analyze disk space** scans a drive or folder on
its page, the figure sweeps a magnifying glass over a drive and small bits fly into it (more slowly
with **Light scan**); when the scan ends with its results it hops once. A tool that runs in the
window at the same time comes first.

Click the figure and it answers with one of about ten small moves, such as a spin, a wink or a
little heart. When you leave the app alone for a minute it starts to look impatient, and after
three minutes it gets sleepy; anything you do in the window wakes it.

## Frequently asked questions

**Is it safe to run a repair?**
Yes. Every repair that changes something asks first and says what it changes. The checks never
change anything. When in doubt, select **Cancel** and ask your IT support.

**Home says "The Endpoint Toolbelt service is not available". What now?**
The checks that need the service, the app list and the repairs cannot run until it is back.
Restart your PC. If it stays like this, select **Copy details for IT** and send it to your IT
support.

**I ran Retry work apps and settings, but my app is still not there.**
That is normal at first. The status says "Retry requested": your PC asked for its apps again, and
installing happens in the background. Wait a few minutes, then select **Check this app again**.
When it says "Sync requested", other people are signed in to this PC, so only the request to your
organization went out; the app is tried again later by itself.

**Will a repair delete my files?**
No. The repairs remove caches and temporary files that Windows or an app creates again by itself.
Your documents stay where they are. **Reset OneDrive** makes OneDrive sync again from the start;
your files stay where they are. When the reset is still running after two minutes, the app does not
start OneDrive a second time and does not say that OneDrive started again: look for its icon in
the icons next to the clock a few minutes later.

**Can I use the app without a network connection?**
Partly. The checks and some tools work offline. Repairs that need Microsoft services, such as a
sync with your organization or Windows Update, need a connection.

**Why is a tool missing, or does it say "Not available"?**
Your organization can switch single tools off. A tool for an app that is not installed, such as
**Start Word in safe mode** without Word, says "Not available" with the reason.

**In which language is the app?**
English only.

**Where do I find an earlier result?**
Open **For IT support**. **Recent runs** lists your newest runs; select one to open its log.
