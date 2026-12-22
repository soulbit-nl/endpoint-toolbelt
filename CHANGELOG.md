# Changelog

All notable changes to this project are documented in this file, newest version first. Each change
is one line of plain language, under at most four headings in this order: **Security** (with the
CVE or GitHub advisory id in parentheses when there is one), **New**, **Improved** and **Fixed**;
a heading without changes is left out. The details of a change, such as request types, fields,
policy values and limits, are in the [documentation](docs/). `build/Test-Changelog.ps1` checks the
format of the unreleased changes; the sections of versions released before this format stay as
they were published.

Version numbers follow the impact on end users rather than strict
[Semantic Versioning](https://semver.org/): changes that users barely notice, such as internal
groundwork, small improvements and fixes, raise the patch number; larger changes that users
notice raise the minor number; breaking changes raise the major number.

## [1.2.3] - 2026-12-22

### New

- Log viewer: reads IME, Configuration Manager, install script and other text logs, marks warnings and errors, and follows new lines.
- The log viewer is offered in File Explorer's Open with for .log files.
- Shortcuts open the log viewer alone: Endpoint Toolbelt Log Viewer in Start, and Log Viewer in the install folder.
- The log viewer opens support and MDM diagnostics packages and checks enrollment, Autopilot and ESP, policies and sync on evidence.
- In a support package the log viewer shows the verdict per app, with its codes, detection rules and next step, and opens its log lines.
- The log viewer opens saved event logs and shows each event with its own fields.
- The log viewer reads Windows Installer, servicing, Windows Update, SetupAPI, W3C, JSON lines, CSV and registry exports by their rules.
- The log viewer says what the error codes in an entry mean.
- Copy proof for IT copies the original lines of the errors and warnings shown, with the time, its clock and what the view hides.
- The log viewer opens files in tabs and opens the tabs of the last time again, with their bookmarks.
- Merge tabs puts several logs and saved event logs on one timeline by their time in UTC, and follows them.
- Highlight rules colour the entries a search finds, kept for the user, also in the technical log of a run.
- The log viewer lists the last 10 files you opened under Recent files, with one choice to clear them.
- For IT support has a group of its own for the log viewer: Logs.
- A bar above a merged timeline says how many logs it holds, with Back to tab.
- A file opened from a package in the log viewer has a Back to package button, which returns to the package's list.
- The log viewer names each log for what writes it, such as Log (Intune Management Extension).

### Improved

- The technical log in View details opens in a window of its own with Open in a window.
- The Autopilot and ESP check recognises Windows Autopilot device preparation, and names a setup of it that failed.
- Open IME logs in For IT support is now the log viewer, which lists the IME logs first among the known logs.
- The entry chosen in the technical log of View details now scrolls into view, below the list.
- An app whose detection or requirement script PowerShell refused (not signed, scripts disabled, ConstrainedLanguage) now says so.
- The engine log ends every run with a plain line: which run, its problems, warnings and changes, and its exit code.
- The technical log in View details is a log reader: typed, tinted rows, filters with counts, search, and the selected entry in full.
- A long explanation on a result is shown one sentence per line.
- A requirement script blocked in the signed-in user's session says so, with both ways out for IT.
- A remediation that an assignment filter excludes is listed as filtered out.
- The device report names remediations that fail or still find their issue under Needs attention.
- The log viewer's search takes several words, OR, a minus to leave a word out, phrases, fields and patterns.
- The log viewer hides lines the IME writes as errors on healthy devices too, and counts them.
- The log viewer goes to the first error, and F8 to the next one.
- The log viewer opens, follows and searches large logs within set limits, without freezing its window.
- The log viewer finds without hiding (F3 for the next match, with a count), goes to a line or a time, and keeps bookmarks.
- Package checks say OK only on complete evidence: a log read in part, a skipped ESP phase or sync sessions without an order are NOT PROVEN.
- The log viewer shows the time between entries, names the encoding and lets you choose another one.
- The log viewer opens .gz logs, and reads any earlier 32 MB part of a large log with the file's own line numbers.
- Times in the log viewer say whether they are UTC, an offset or local time.
- The window of a run's technical log says on top when the run ran, or that it still runs.
- Package checks read the registry dump in MDM diagnostics, which has another layout than a registry export.
- The Enrollment check judges only the device's own sign-in errors, and lists other sign-in errors by code.
- The Autopilot and ESP check says NOT PRESENT on a device in use that tracks no setup, instead of NOT PROVEN.
- The Policies check finds failed commands as newer Windows versions write them, and lists the warnings by kind.
- The Sync check treats throttling before a later successful sync as past, and warns when a newer session did not finish.
- The Sync check also judges the declared configuration enrollment Windows links to Intune.
- Only WARNING and PROBLEM show as a warning and an error in the list of a package; NOT PROVEN is information.
- An empty log viewer says how to start, and its search box shows a short example with the whole syntax in a tooltip.
- Highlight rules show their colour as a swatch, and move down as well as up.
- Configuration Manager dates in the log viewer show as yyyy-MM-dd, as in the reports.
- The log viewer names a file that is not text, and says when a vendor does not publish its log's layout.
- Tool rows in For IT support say what the tool does and mark the few that are for IT; a search says why it found a tool.
- The network page shows each adapter's IP address and says which adapter is chosen; Renew IP is now "Get a new IP address".
- The device report opens first as a page, then Report as text and the support package; Copy details for IT is a link beside All runs.
- Disk analysis shows percentages of the used space, sorts its lists, shows when a file changed and what kind of file it is.
- Disk analysis marks Windows' own files and space, explains the striped part of the map with a legend, and can list the files of one type.
- The device report and the disk report name each check as the app does, count the checks that are OK, and fit narrow windows.
- A repair that needs a restart no longer shows the checks as plainly healthy: the summary says to restart first.
- The result panel says the next step under the status, and a tool that changed something says so in its log.
- The running list says "needs a look" or "it did not work" instead of a bare WARNING, and buttons that wait say why on hover.
- App diagnosis is now called Check my apps.
- Problem pages are shorter: tools show only name and button, and Open Company Portal is a link beside the verdict.
- The update notice says who brings the new version and links the product page.
- About shows the support contact, where logs are kept and what the version check asks.
- The heaviest repairs (Full IME reset, Repair Windows Update) say so in a warning frame before they start.
- Back up recovery key asks first and says that it saves the key of the drive Windows runs from.
- The Teams question names its buttons by what they do, and texts say "next to the clock" instead of "notification area".
- Problem pages put the step that fits first, and ask which Office app closes instead of giving an order.
- After Not yet, a problem page says to do the result's next step first and to go to IT support after that.
- A merged timeline lines up its texts under each other, and Merge tabs is off while it shows.
- The app list says "Installed, but not detected", the same words as an app's details and Intune.
- The next step of a result and the time a repair takes are said once, and the repair time is the same on every page.
- The log viewer's filters explain in a tooltip what they show, and highlight rules can only be moved or removed once one is chosen.
- Apps no longer assigned are not counted as work apps; they wait in a collapsed group below the app list, and search finds them.
- Reset OneDrive is now under Microsoft 365 in For IT support, and every group fits the window with a status below it.
- The app list and the tool search have a Clear search button.
- After a retry the result says "App installed", or "App removed" for an app that was removed.
- Disk analysis calls its map view Map.
- The App check explains 0x82AC000B and names a sync failure once.

### Fixed

- A sync Intune throttled (0x801901AD) that Windows retries is information when a sync succeeded in the 24 hours before; else a warning.
- A result from an earlier window is no longer offered again once you saw it; only each tool's newest is offered, with its time.
- A rollout of the same version now writes the branding values it passes and removes the ones it leaves out.
- The detection rule check no longer loses a detection script's run when the IME names the script again in its error text.
- The status words of a run's steps no longer run into the step names at larger text sizes.
- An app whose script PowerShell refused shows Failed and needs attention, instead of "not meant for this device".
- A requirement script's run no longer stands for the detection script, and a run in the user's session gets its right time.
- The log says "apps installed but not detected" instead of a wrong plural.
- The analysis no longer warns about the last MDM sync after a sync that finished.
- The analysis now finds MDM setting failures as Windows writes them, without Microsoft 365 Apps or Windows Hello on a virtual machine.
- The IME log reader keeps a record over several lines whole and reads more of the app log.
- A remediation that still fails no longer says its exit code tells which script failed.
- An app failure with a code the IME does not classify is reported, without advice to retry.

## [1.2.2] - 2026-12-14

### New

- Branding: an organization can set its colours, logo and name, its own mascot or none, a Home welcome and its support phone, mail and links.
- Branding comes from policy, a managed brand kit or the installer (BRANDKIT=), per value in that order, and survives updates.

### Improved

- The device report and its web page have a Device registration part: the deeper dsregcmd facts, each explained.

### Fixed

- Analyze disk space: on a device that refuses to read the list of user profiles, it says so and scans nothing, instead of stopping.
- After a step, a newer record of the other scope, another revision or an older record no longer counts as Done.
- An app that fails again after it was detected opens its issue again with the newest error, also in the report.
- Detection rule check: a policy list the IME writes as one line of several MB is read, so the rules are checked.
- Support package: an app that its requirements rule out, such as an update for an app not there, is no failed detection.
- Support package: an app installed but not detected keeps its error code and next step when the IME detects it again.
- Reset OneDrive: when the OneDrive from before the reset keeps running, the result is "Not reset", not "Reset requested".
- My device is blocked: after Check compliance settings the page fits its window again; the verdict says the result once.
- Check Microsoft connections: a proxy that redirects to a host that never answers is seen as the proxy answering itself.
- Reset OneDrive no longer says the reset worked: OneDrive starts again also after a reset it could not do.
- An app offered in Company Portal whose rules are not in the log says a fixed rule shows at the next check-in.
- An automatic attempt is promised only for a required app; an app from Company Portal gets no retry time.
- The app card counts detection rules passed, failed and not checked, and says "none fails" only when all were checked.
- A failed dependency is no longer named as the cause unless the device records that link.
- A support package holds only the report built for it, and lists in NotAdded.txt what is missing.
- An uninstall assignment is called removed only when the device records that the app is gone.
- Check Microsoft connections: an answer through the machine proxy alone no longer shows green when your route asks for sign-in.
- Check Microsoft connections: download optimization through an inspecting proxy is no longer called not reachable.
- Check Microsoft connections: a proxy that answers itself, such as with a sign-in redirect, is still seen while the app is busy.
- Reset OneDrive: a reset that still runs keeps the request open and claims no restart.
- Bring my window back: a window Windows did not bring to the front is no longer reported as in front.
- Analyze disk space: shares and file counts are worked out again after the service measures closed folders.
- Analyze disk space: a folder measured in part with nothing counted is unknown, and the page no longer says all were measured.
- Analyze disk space: an export during the measurement is one moment, and the button works again after a failed export.
- Analyze disk space: the exported page shows the scan's time and the export's apart.
- Analyze disk space: a screen reader names the text field of the drive or folder box.

## [1.2.1] - 2026-12-08

### Improved

- About and the exported pages show the publisher's new logo.
- An app that installs but is not detected shows each detection rule checked on the device, with similar keys or paths.
- After a step, an app whose package needs fixing keeps its own finding instead of "Awaiting evidence".
- An installer that ends with success within seconds while nothing its rules look for exists is named as such.
- The window no longer has a Close button of its own; it closes with its title bar, as other Windows apps do.
- Analyze disk space: the treemap shows the largest files as blocks and marks the file or file type chosen in the lists.
- Analyze disk space: the folders on the treemap take their own colours in every folder you go into.
- The mascot answers a click with one of ten small moves, and grows impatient, then sleepy, when the app is left alone.
- An app's view shows Open in Company Portal as a button, lined up with the text below it.

### Fixed

- Analyze disk space: in a window that is not wide, the treemap now opens at the folder chosen in Folders.

## [1.2.0] - 2026-12-07

### New

- Analyze disk space, on Home and in For IT support: folder tree, largest files, file types and treemap while it scans, also as a web page.
- Folders you cannot open show the size the service measured for them, never their contents.
- Run several tools at once: checks run beside a repair, and each user can have up to three runs.
- Start another tool while one runs; a button in the bottom line lists the runs and their results.
- Microsoft 365 Apps is a row of its own in the work apps, with its state and the reason when it failed.
- The setup offers Repair and Remove when the same version is already installed.
- A read-only device diagnosis for the app and the trusted service caller, also as JSON in the support package.
- The exported pages have an About panel with the publisher's logo, the licence and the trademarks.
- The mascot sweeps a magnifying glass over the drive while Analyze disk space scans.

### Improved

- SoulBit Software B.V. is named as the copyright holder in the licence, About and the file properties.
- Show my apps (Alt+Y) beside View details opens the work apps that need attention.
- Home and the status stay calm when only IT support can help with a work app or a health check.
- Back on an app's page returns to the list or search you chose it from.
- Check Defender blocks warns only for blocks of the last 3 days and says when the newest one was.
- The exported device report has a new look, shared with the disk space report: a side bar and a tab per view.
- The exported device report starts with what needs attention; a printout shows every view.
- Tiles and rows on Home and Choose a problem have the icon colour of their For IT support group.
- Work apps assigned as available read "Not installed (available)", the term Intune uses.
- A tool whose findings are all OK or information ends with exit code 0 and an INFO status.
- Three results that did not finish (timers, app content folders, an interrupted cleanup) are now warnings.
- My problem is not listed says what its page offers: contact IT support with the device's details.
- On a wide window, Home, Check my apps, For IT support and Analyze disk space show the list beside the chosen item.
- The support package's diagnosis explains an offline device on its own, with the user's sign-in in diagnosis/user.json.
- The support package holds a readable diagnosis, Diagnosis.html, and its device report lists the same findings, for reading without tools.

### Fixed

- Windows Update code 0x80004004 is explained as an operation that was stopped, not as an unknown code.
- A failed work app's details no longer take a detection pass for a new install attempt.
- Every text on the exported pages has a contrast of 4.5:1 or more in light and dark.
- Retry work apps and settings and Full IME reset follow a started sync to its end instead of "not verified".
- Free up disk space says that the space freed is not known when Windows did not report it.
- Analyze disk space keeps custom FSLogix cache, write cache, proxy, difference disk and log folders closed.
- Failed Win32 apps in the support package's diagnosis carry their names instead of an empty name.
- The support package's diagnosis gives evidence for a device without a pending restart.

## [1.1.2] - 2026-11-26

### Added

- **Retry work apps and settings in For IT support:** the first tool of the group Apps, so it can
  be started at once instead of only from the app path. Its page says in one sentence how the work
  apps stood at the last check, for example "2 of 14 work apps need attention (Contoso Agent,
  Contoso VPN), read today 09:12.", with **Show the apps** to the full list and Back to this page.
  It cannot be switched off, and it is off without the app installer (IME), as on the app path. A
  Retry started before the app read the work apps (from here, Home or a fix link) now reads them
  first, so it is checked afterwards. Retry runs count on the Apps tile.
- **A newer version is said:** once a day the app reads one small file from the publisher's
  website to see whether a newer version of Endpoint Toolbelt exists. If so, once per version a
  small notice at start-up says it, with a link to the release notes on the product's page, and
  About names it. The app never downloads or installs anything itself. The request carries no data
  about the device or the user; the site sees the internet address and the time, as every website
  does. "Check for new versions at start-up" switches the look off and on: in About for one user,
  and for the device on the installer's first screen (checked by default; on a first install and on
  an upgrade of a device where nobody chose yet) or with the MSI property `UPDATECHECK=0` on a
  silent install; the policy value `UpdateCheck` = 0 switches it off for everyone. Off means no
  request at all. **Check now** in About looks at once and says what it found, with a link to the
  Release notes when a newer version exists.
- **Export report as HTML** (For IT support): saves the device report as one web page in the
  Downloads folder and opens it. It holds the device facts, every health check, every work app
  with what the device recorded, its next step and what IT support needs to find it in Intune,
  and the newest 20 actions. The page is a single file without script that loads nothing from
  elsewhere, and drops the invisible characters that can make a name read differently.
- **Check Defender blocks** (For IT support, Defender & security): reads what Microsoft Defender
  logged in the last 14 days, without changing anything: threat detections, attack surface
  reduction rules, controlled folder access (an app kept out of a protected folder) and network
  protection (a blocked connection), each blocked or only audited. One card per thing that was
  stopped, such as "c.exe was blocked 4 times ... Started by explorer.exe", with a count, the
  newest time and what IT support needs for an exclusion, an allowed app or an indicator. A
  destination is shown by its host name only, and a detection says what Defender did with it
  (or that its action failed, as an error for IT support). A result that found nothing says that SmartScreen in
  Microsoft Edge and the firewall are not part of the check. An empty log is a warning, and a
  Microsoft Defender Antivirus in passive mode or switched off is named instead of "nothing found". The user sees the device's
  events and their own; other users' events and events without a user are counted only, and a
  path in another profile is not shown in any of its forms. A new read-only service action,
  `CheckDefenderBlocks` (13), which `DisabledTools` can switch off.
- **Install screens:** with Bit, the app's helper, an install started by hand shows its progress and then "Endpoint Toolbelt is
  installed." with Finish (the app is opened from the Start menu); the same package again says it is already installed,
  and a failed install points to the install log. An administrative install (`msiexec /a`) says
  the package is unpacked. A silent install (`/qn`, Intune) shows no screen.

### Changed

- **Check Defender blocks: a short status.** With blocks or detections the status reads "Microsoft
  Defender blocked or detected something in the last 14 days. See the details."; the counts are in
  the details. For IT support no longer shows the line "Copy details for IT, then ..." under a
  status, so the page fits the window without scrolling (Copy details for IT is in the details).
- **A check's answer shows at once.** Check Defender blocks, Check Windows Update, Check Microsoft
  connections and Check compliance settings say their answer in a sentence below the result when
  they end, also when all is well, instead of only "completed"; **View details** shows the cards.
  The details have their own **✕**, which closes them and not the app.
- **Tool rows and tiles** show a result of the last 24 hours only; an older run, which may no
  longer be true, shows nothing there (Recent runs still lists it), and a tool that never ran no
  longer says "Not run yet". A run that found nothing to repair reads OK.
- **Check Defender blocks: health facts.** With Microsoft Defender Antivirus active, the result
  also says when the last quick and full scan ended, whether real-time protection, the antivirus
  or the antispyware was switched off in the last 14 days (and whether it is on now), a change
  tamper protection blocked, a real-time protection feature that failed, and a failed update (a
  warning until a later update succeeded). A good result reads, for example, "Last quick scan
  today 03:34. Protection was not switched off in the last 14 days." A controlled folder access
  card names the protected folder, as Defender logs it, instead of calling it a file.
- **Export report as HTML** runs the read-only checks first (the app diagnosis, Check Windows
  Update, Check Defender blocks, Check Microsoft connections, Check compliance settings), so the
  page always holds results of this moment, each with its time. When the service does not run one
  (its hourly limit of read-only checks, another action), the page shows the newest stored result
  and says so; the export is never refused. The page starts with a table of contents and a
  summary that link to each section; the work apps that need attention come first and the rest
  is folded.
- **For IT support:** six groups instead of four, so every group fits the window with a run's
  status shown and has room for new tools: Apps, Sign-in, Microsoft 365 (Clear Teams cache and the
  four Office safe modes), Windows (Sync clock, Check and Repair Windows Update, Bring my window
  back), Defender & security (Update Defender definitions, Check Defender blocks, Back up recovery
  key, Check compliance settings), and Network & storage. Each group's tile has an icon in a colour
  of its own (never the green, amber or red of a result; the system's colours in high contrast).
  The three report buttons read **View report**, **Export HTML** and **Support package**, side by
  side in one row; the page lists the three most recent runs, and All runs opens the rest.
- **Upgrade with the app open:** the setup says Endpoint Toolbelt is open and offers **Close it
  and continue**, instead of Windows' Retry, Ignore and Exit.
- **Work apps:** when no app needs attention, the page says so and lists the apps at once, instead
  of an empty list with only "Show all".
- **Configuration profiles:** a failed command on an Office installation that succeeded on the
  device (the MDM client sends it again) is no longer a failed setting; the report counts it apart.
  A real Office installation failure reads "Installing Office (Microsoft 365 Apps)".
- **Repair Windows Update:** follows Microsoft's "Common Windows Update errors" page for more
  codes. Five component store codes (`0x800F0831`, `0x80073701`, `0x8007371B`, `0x80070570`,
  `0x800F0825`) take the system file repair; six network codes (`0x80072EFD`, `0x80072EFE`,
  `0x80D02002`, `0x8024401B`, `0x80072F8F`, `0x80200053`) take the download route and no longer
  start DISM and SFC as unknown codes did. Twelve codes the app did not explain now have plain
  words and a next step, and `0x800F0922` names the documented licensing token fix for IT
  support next to the EFI system partition.

### Fixed

- **Apps offered in Company Portal no longer wait for evidence after a Retry:** Retry work
  apps and settings recorded a step for every failed app, also for apps assigned as available. The
  app installer (IME) never starts their next attempt (only Install or Retry in Company Portal
  does), so they read "Awaiting evidence" until the step was a week old. Retry now leaves them out
  (an app also required for the device or the user stays in), and a step recorded for them is
  removed at the next check: they show their own finding and next step again. When none of the
  apps is one Retry retries, its status says so instead of "the IME retries them".
- **The status after a post-check of the apps** no longer reads OK while the same app diagnosis
  found other apps that need attention: after a Retry work apps and settings, or a step for one app,
  it says that the checked app is detected and how many other apps need attention, as a warning.
  Recent runs already said Problem for such a run.
- **Export HTML:** when the app diagnosis could not run again for the report (another action, the
  hourly limit, no service), the summary no longer shows the apps as a fresh green result: it says
  from when the reading is and that it was not read again.

## [1.0.1] - 2026-11-18

Fixes from an external review of 1.0.0, and links in Programs and Features.

### Added

- **Programs and Features links:** the MSI sets `ARPURLINFOABOUT` (`https://soulbit.app/go/endpoint-toolbelt`)
  and `ARPHELPLINK` (`https://github.com/soulbit-nl/endpoint-toolbelt`), the About dialog's two
  links, so Windows and packaging tools can find the documentation.

### Changed

- **README:** the introduction names the handover to IT support with the evidence, instead of a
  sign-in example.

### Fixed

- **Device health:** when Windows servicing's restart state cannot be read, the restart row is a
  warning, "Restart status unknown", instead of "No restart pending". A restart this app's own
  repair asked for still shows as such. The unknown state is not shown as a restart that waits.
- **Retry work apps and settings:** while other people are signed in, the IME restart and the
  timer clear are skipped. The run's log now says so instead of "The IME restarted", and the
  status says "Sync requested" instead of "Retry requested". The exit code stays 0.
- **Docs:** the admin guide asks for evidence before an attack surface reduction rule is treated as
  the cause of error 1920. Service Control Manager event 7000 with "Access is denied" is the
  symptom; Defender event 1121 confirms the rule; without it, read the MSI log first. The deployment
  status says the MSI was installed through Intune; supersedence is not tried yet.

## [1.0.0] - 2026-11-18

The first public release.

### Added

- **Home:** one verdict in plain words, the device health as a count with Show all (the ten checks
  on a view of their own), the most common problems as tiles, and "Need a person?" with Create
  support package, Copy details for IT and Contact IT.
- **Device health view** (read-only, as the signed-in user): ten checks in plain words: the link
  to the organization (Intune connection), the work app installer (IME), the work account, Windows
  Hello, the connection to work services, the work settings (configuration profiles), a pending
  restart, free disk space, the clock and Microsoft Defender.
- **Problem paths:** "App won't install", "Keeps asking to sign in", "Can't connect", "An Office
  app closes", "OneDrive doesn't sync", "My device is blocked or 'not compliant'", "Windows Update
  fails" and "A window is off the screen": each checks first, changes nothing until the user
  chooses a step, asks "Does it work now?" after a repair, and gives Copy details for IT with the
  whole case. "My problem is not listed" hands over to IT support.
- **Apps on this device:** per app what the device recorded, how far its newest attempt got (with
  the installer's exit code in plain words) and one next step; a search over every app; one row
  per app assigned to both the device and the user. After a step the app is "awaiting evidence"
  until a new record shows it detected. A record Intune no longer assigns reads "No longer
  assigned to this device" or "to you", only on proof from the Intune Management Extension's own
  check-ins; nothing is changed or removed.
- **Repair actions** run by the service as SYSTEM: Retry work apps and settings, Clear downloaded app
  content, Full IME reset, Repair Windows Update, Back up recovery key, Sync clock, Update
  Defender definitions, Free up disk space and Get a new IP address; read-only Check Windows
  Update and App diagnosis; Create support package, saved as `Toolbelt_yyyyMMdd.zip` in Downloads
  with an index of what it took and left out.
- **User-context tools:** Check Microsoft connections, Reset Company Portal data, refresh or
  reset the work account sign-in, Clear Teams cache, Office apps in safe mode, Reset OneDrive,
  Check compliance settings and Bring my window back (windows off the screen listed first).
- **For IT support:** every tool in four groups with a search, the device report, the run
  history and the technical log of each run.
- **Configuration** through the MSI or Intune and Group Policy (`HKLM\SOFTWARE\Policies\EndpointToolbelt`):
  cooldowns, rate limits, the support link and text, the multi-session gate, a trusted service
  caller, and `DisabledTools` to switch single tools off.
- **Security:** a standard user can only request a fixed set of actions; the service enforces
  confirmations, cooldowns, rate limits and the multi-session gate, never follows links, and
  logs to the event log. Every regular expression has a time limit. The engine is an executable and the product installs no script file,
  so it runs under App Control for Business with script enforcement.
- **Installer:** a per-machine x64 MSI (WiX 5, core elements only) with upgrade, repair,
  downgrade refusal and a clean uninstall. The MSI and the executables and assemblies in it are
  signed by SoulBit, with a timestamp.
- **Guides:** a user guide, an IT support guide and an admin guide.

### Known limitations

- English only, x64 only, no ADMX template.
- On a virtual machine that does not run on Microsoft Hyper-V, the Windows Hello and clock checks
  can show a warning that does not apply to a virtual desktop.
- The attack surface reduction rule for prevalence and age can block a new release on its first
  days; see [docs/asr.md](docs/asr.md).

[1.0.1]: https://github.com/soulbit-nl/endpoint-toolbelt/releases/tag/v1.0.1
[1.0.0]: https://github.com/soulbit-nl/endpoint-toolbelt/releases/tag/v1.0.0
