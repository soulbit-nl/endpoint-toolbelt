# IT support guide

This guide is for the service desk and second-line engineers who get a ticket from a user who
used Endpoint Toolbelt. It explains what the user can send you, how to read it, what every
check and tool does, and when a problem is beyond the Toolbelt and needs to go further.

- What the user sees and does: [user guide](user-guide.md).
- Installing, configuring and switching tools off: [admin guide](admin-guide.md), with the
  value table in the [admin guide](admin-guide.md#configuration).
- How the parts work together: [architecture](architecture.md); the security model:
  [security](security.md).

Endpoint Toolbelt has no central console. You see only what the user hands over: the text of
**Copy details for IT**, a **support package** in their Downloads folder, or a run log saved
there. Everything below is read on the device, by the user's app and by a Windows service that
runs as SYSTEM.

The support ZIP includes `diagnosis/analysis.json` and `diagnosis/user.json`. Together they explain
an offline device on their own: the header names the device (Entra device ID, tenant ID, Windows
build, enrollment ID, time zone) and the parts of the package that could not be collected, the
areas give one verdict per part of the device and of the user's sign-in, and the issues list what
failed. Check each source's coverage before interpreting the count of failed attempts. An uncertain
state means the available evidence did not establish the app's later state. The format is in the
[diagnosis contract](diagnosis-contract.md).

To read them without any tool, open `Diagnosis.html` at the top of the ZIP in a browser: the same
diagnosis as one page (see [Read the package without tools](#read-the-package-without-tools)).

## What a user can send you

| What | Where the user gets it | What it holds |
|---|---|---|
| Copy details for IT | A link or button on Home, on every problem page, on "My problem is not listed" and in the details drawer of a result | A short ticket text: a reference, the device facts, the evidence, what ran and the next step; for a support package also the zip's name and SHA-256 |
| Support package | "Create support package" on Home and on "My problem is not listed", "Support package" on For IT support | `Toolbelt_yyyyMMdd.zip` in Downloads, with logs, app state and an index |
| Run log | Saved by the app after a run that did not end well | `EndpointToolbelt_<Action>_<run ID>.log` in Downloads |
| Device report | For IT support, "Report as text" | `HealthReport.txt`: every detailed check with its technical name |
| Device report as a web page | For IT support, "View device report" | `EndpointToolbelt-Report-yyyyMMdd-HHmmss.html` in Downloads: the device report plus every work app and the read-only checks, run first |

![The For IT support tab](images/for-it.png)

When a newer version of Endpoint Toolbelt exists, once per version a small notice at start-up says
it, with a link to the release notes on the product's page, and About names it. The app never
installs it: deploy it as you deployed the app. The user can switch the check off in About ("Check
for new versions at start-up"); the admin guide says how the check works and how the installer
property `UPDATECHECK` and the policy value `UpdateCheck` switch it off.

## Read a "Copy details for IT" ticket

Each line is `Label · text`. The device name and the user name never appear: where a line would
contain them, they read `[device]` and `[user]`. No log lines are copied, and a success is
claimed only when the run's end was confirmed.

```text
Endpoint Toolbelt · Sync clock · Reference 3f9c2a71
App version · 1.2.0
Last restart · 2026-11-02 08:12 UTC+01:00 (12 days ago); for IT: the device has not restarted for 12 days
Join type · Microsoft Entra joined
MDM enrollment ID · 11111111-2222-3333-4444-555555555555
Network · connected yes, Wi-Fi, usable address yes
Health · 1 warning: Clock; 9 OK
Evidence · 2026-11-14 10:42 UTC+01:00 · engine summary · OK: The clock is correct
Action · Sync clock, run by the service as SYSTEM
Outcome · The clock is correct.
Next · None needed.
```

This is an example; the texts differ per run and per version.

| Line | What it tells you |
|---|---|
| First line | The product, the run or page it was copied from, and the **Reference**: the run ID. Use it to find the run log and the service and engine log lines. `none` means the text was copied from a page, not from a run. A check that runs inside the app has an ID that starts with `local-`. |
| App version | The Toolbelt version on the device. |
| Last restart | When Windows last started, with its age. A week or longer, or a pending restart, adds a line for IT. The app never restarts the device itself. |
| Join type | Microsoft Entra joined, hybrid joined, registered as a personal device, domain joined only, or not joined. |
| MDM enrollment ID | The EntDMID of the Intune enrollment; only when exactly one enrollment exists. Use it to find the device in Intune. |
| Network | Whether a physical adapter is connected, its kind (Wi-Fi, Ethernet or another adapter) and whether it has a usable address. Never an address, an adapter name or a Wi-Fi name. |
| Health | The ten health checks in one line, with the ones that need attention named. |
| Evidence | When, from which source (the engine's summary, a run still going, a service result without an engine summary, a check in the app) and the top result card. |
| Action | What ran, and as whom: the service as SYSTEM, or the app as the signed-in user. A run that changed nothing ends this line with "; nothing on this device was changed". |
| Tried | On a problem page only: the tools that ran on that page in this app session, with their date and time, outcome and reference, at most six. After a repair the user may have answered "Does it work now?": `Works now: yes`, `not yet` or `not tried`. That answer is the user's, apart from the run's own result. |
| Outcome | The result, or "Still running when this was copied", or "Finished, but the result is not confirmed". |
| Next | The step for the user and the step for IT support. "None needed." only after a confirmed success. |
| Post-check | Only for an app after a step: the original diagnosis, the step and its time, and what a later diagnosis found. See [The post-check](#the-post-check). |

A ticket copied from Home or a problem page has `Reference none` and the action line says the
text was copied from that page and that nothing ran. A ticket from **My problem is not listed**
says that the problem is not one of the listed ones; the user describes it in their own words.

## Read the health checks

The app runs ten checks when it opens and after every tool. Home shows only a count ("All 10
checks OK." or "1 problem, 2 warnings, 7 OK."); **Show all 10** opens the rows as a view of their own (Back returns to Home).
Home's title names a finding only when the user can act on it now: an app whose step is a restart,
Retry work apps and settings, Check Microsoft connections, Company Portal after a failed install of
an available app, choosing between two apps of one name, or checking again after the user's own
step; or a row with a fix that is not switched off, a pending restart, or a Windows Hello PIN to
set up. An app that waits for the IME's own attempt, has Copy details for IT as its step (also when
its record is older than seven days) or has no step is counted on a calm line in the health card
("2 work apps need attention · Review"; "1 other work app" beside an app title). An app diagnosis
that did not run through takes that line instead ("The app check is not available on this device
yet", "Your apps could not be checked", "The app check did not finish"), and Home's line then says
the apps could not be checked; configuration profiles, a Windows Hello the device cannot
use, a missing IME and a state that could not be read stay in the count only. With nothing to act
on, Home's title is "Nothing for you to do right now" without a severity word. On screen a
row with a technical name shows a plain name; Copy details for IT uses the row names below; the
device report lists the detailed checks by their technical names.

| Status | Meaning |
|---|---|
| OK | Nothing to do. |
| Info | OK, and it tells you something, for example that a setting does not apply on this machine. |
| Warning | Needs a look. Shown in the app as WARNING. |
| Problem | Something is wrong. Shown as PROBLEM. |

A row combines several detailed checks, shows the worst of them and names that part ("and 2
more"). Its fix link is the first tool that fixes one of its parts; the link asks the same
confirmation as the tool's own button.

| Row (plain name) | Reads | Thresholds | Fix the user is offered |
|---|---|---|---|
| Intune connection ("Link to your organization") | The enrollment in the registry (the service), the Intune MDM device certificate, the last MDM sync from the MDM event logs (the service, last 30 days) | Enrollment: one is OK, none is a Problem, more than one a Warning. Certificate: under 30 days or expired is a Problem, under 60 days a Warning. Last sync: up to 24 hours OK, up to 7 days Warning, older a Problem | Retry work apps and settings |
| App installer (IME) ("Work app installer") | The IME service state; its last check-in from the IME's own log (the service) | Service not running is a Problem; not installed is a Problem without a fix. Check-in: same ages as the sync. A failed check-in after the last good one (401, 403, a proxy error, no sign-in token) is a Warning, or a Problem when the last good one is older than 7 days. Right after a start the row is OK: "The app installer (IME) started again; first check-in in about N min" (after a device restart: "Starting after the device restarted; first check-in in a few minutes") | Retry work apps and settings |
| Work account | `dsregcmd /status` as the user: join type and sign-in token (PRT) | Entra or hybrid joined without a token is a Warning. Registered or not joined needs no token. Domain joined only or not joined is a Warning | Refresh work account sign-in (for the token) |
| Windows Hello | `dsregcmd` (NgcSet, policy, eligibility, remote session) and the "Use Windows Hello for Business" policy | Set up: OK. Required and not set up: Warning with the PIN step. Required on a device that cannot use it: Warning, contact IT. A virtual machine, a multi-session host, a remote session or not required: Info | None |
| Network to Intune ("Connection to work services") | One TCP and one HTTPS attempt to the device management service, directly or through the user's proxy, and through the machine proxy | Answered: OK. An inspecting proxy, answered for the user only, answered for the device (machine proxy) only, or not confirmed: Warning. A network sign-in page, a failed secure connection or not reachable: Problem | Check Microsoft connections |
| Configuration profiles ("Work settings") | The MDM admin event log (the service): settings that failed to apply or to be removed in the last 7 days; the Microsoft 365 Apps installation (Office CSP) is an app and is judged with the work apps instead | Any failed setting is a Warning, with the first three named in plain words and when each last failed; a failed removal reads "removing ... failed". The log is not compared with the current assignment: a failure stays listed for 7 days, also after the setting applied or its profile was unassigned, and the hint says so. Never a Problem. Only Windows Hello settings that cannot apply on a virtual machine or multi-session host: Info | Retry work apps and settings (a link; Check this PC again is the main step) |
| Free disk space | The system drive | Under 5 GB a Problem, under 15 GB a Warning | Free up disk space |
| Pending restart ("Restart") | The servicing and Windows Update restart flags, and the Toolbelt's own restart marker | A Warning or OK, never a Problem; flags that cannot be read give the Warning "Restart status unknown" (the marker still wins), never OK | None: the user restarts when the organization allows it |
| Clock | The time source and its offset (`w32tm`), the virtual machine time provider | Under 60 seconds OK, under 5 minutes a Warning, 5 minutes or more a Problem. Kept by the virtual machine host: Info | Sync clock (only when the time service is not running or the offset is off) |
| Microsoft Defender | Defender's status through WMI | Passive or EDR block mode: OK. Real-time protection off: a Problem without a fix. Security intelligence older than 7 days: a Problem, older than 3 days: a Warning | Update Defender definitions |

The first three rows offer **Retry work apps and settings**; every other row gives its own step
or none. A row without a fix whose hint names IT support ends with "Contact your IT support."

### The device report

**Report as text** (For IT support) runs the checks again and opens `HealthReport.txt`
(`%LOCALAPPDATA%\EndpointToolbelt\`). It is also in every support package. Its parts, in order:

1. The time it was generated, the user's time zone, and the device clock's zone when it differs.
2. The first-line facts: last restart, join type, MDM enrollment ID (EntDMID), network.
3. Device facts: device name, serial number, model, Windows version, the user's UPN, tenant name
   and ID, device ID, IME version, the service's state, the last run.
4. HEALTH CHECKS: a summary ("Problems", "To check"), then every detailed check on one line,
   `[Status] name detail`, with its technical name (MDM enrollment, MDM certificate, Sign-in
   token (PRT), Time sync, Defender Antivirus, ...) and details such as the log the last sync was
   read from.
5. The local compliance settings: BitLocker, Secure Boot, TPM, the firewall per profile and the
   Windows build. These are what Intune compliance usually checks; the report never gives a
   compliance verdict.
6. MICROSOFT 365 APPS: version, platform and update channel.
7. INTUNE CONNECTION (when the service answered): the enrollment's tasks, a disabled Intune
   task by name, and the machine kind.
8. DEVICE REGISTRATION: the dsregcmd facts behind a hard join or sign-in problem, each with one
   sentence on what it means and what to check (below).
9. RECENT ENDPOINT TOOLBELT ACTIONS: the last five history lines.

#### Device registration

The health checks already turn the join type, the tenant, the sign-in token and Windows Hello for
Business into a verdict with a next step. This part adds the deeper facts from `dsregcmd /status`
in the user's own context:

| Line | From dsregcmd | What it says |
| --- | --- | --- |
| Device auth | DeviceAuthStatus | SUCCESS: the device proved itself to Microsoft Entra ID. FAILED: most often the device object is disabled or deleted there; a deleted device has to join again. FAILED. ERROR: the test could not run, which needs a connection to Microsoft Entra ID as the system account |
| TPM key | TpmProtected | Whether the device key is in the TPM. NO is normal on a virtual machine without a virtual TPM |
| Key provider | KeyProvider | The TPM's provider or Windows' software provider |
| Key sign test | KeySignTest | Whether a test signature with the device key worked; FAILED means the device has to register again. dsregcmd only tests it when it runs as an administrator |
| Key recovery | AadRecoveryEnabled | YES: the device's keys cannot be used and the next sign-in should register the device again |
| Token attempt, Token credential, Token network, Token answer | Attempt Status, Credential Type, HTTP Error and HTTP status, Server Error Code and the AADSTS code of Server Error Description | Only when there is no sign-in token, of the newest attempt dsregcmd shows (its acquire and refresh attempts each have their own block; the fields of two are never mixed, and an on-premises token's attempt on a hybrid device is never taken for it): its status code, the credential it used, whether the request got through to Microsoft Entra ID or was refused, and Entra ID's reason |

A value is shown only in the form it is expected to have (a status word, a code); otherwise the
line says so. The user's identity, the correlation ID, the endpoint and the error description are
never shown: of the description only its AADSTS code. The full output is in the support package
(`dsregcmd_status_user.txt`).

The copy in a support package ends with one more part, DIAGNOSIS: the package's diagnosis in
short (below). The file on the device does not have it.

![A device report](images/device-report.png)

### The device report as a web page

**View device report** (For IT support) runs the health checks again, then the read-only checks (the app
diagnosis, Check Windows Update, Check Defender blocks, Check Microsoft connections and Check
compliance settings, one after the other, the status saying which), saves
`EndpointToolbelt-Report-yyyyMMdd-HHmmss.html` in the user's Downloads folder (a new file each
time) and opens it in the user's browser. It holds what the text report holds, as tables, and adds
the checks and the work apps:

- **Form:** the page has the form of the disk space page: a side bar with the overview and the
  views, a title with the device, the user, the time and the version, an overview, and the views as
  tabs (Health checks, Checks, Work apps, Device, Recent actions). The tabs work without script: a
  link to a view or a part of one (from the side bar or the overview) opens its tab, and the row of
  tabs stays at the top of the window while the view scrolls. Light and dark follow the browser,
  with every text at a contrast of 4.5:1 or more in both (the names on the disk page's map too);
  a printout shows every view. Both pages share one look: a dark side bar with the
  product's logo (it moves gently, and stands still when the reader's system asks for less motion
  or on paper), and at the foot of the side bar a link **About** and the version. **About** opens a
  panel of its own (no tab is drawn open while it shows) that starts with "Endpoint Toolbelt by" and
  the publisher's logo (the word with "SOFTWARE" under it, Bit on the t with happy eyes and his grey
  block as the dot on the i; it stands still, in the version for the page's light or dark colours and
  the light one on paper), then what made the page, the copyright, the MIT License (its full
  text folded), the Microsoft trademark notice and the note that the publisher's name and logo are its
  trademarks and not covered by the MIT License; a printout ends with it. In a narrow window the side
  bar, with that block, stands above the page. Neither page has a footer or a notice line below its title.
- **Overview:** four tiles (how many items need attention, how many health checks are OK, the work
  apps and how many need attention, the device's name and Windows version); **Needs attention**,
  which lists each read-only check whose result is a warning or a problem (Check Defender blocks
  first), each health check that is not OK and each work app that needs attention, with its status
  word, each linking to its place ("Nothing needs attention in these checks." when there is none);
  and **Results**: the health checks in counts, the work apps and each check's result.
- **Health checks:** the counts, then every check with its status, what was found and the hint for
  IT support.
- **Device:** the device's facts beside the Intune connection, and below them the device
  registration facts.
- **Checks:** each read-only check with when it ran, its result and its cards (a problem or a
  warning open, the rest folded). The app diagnosis, Check Windows Update and Check Defender
  blocks run in the service and count toward its limit of read-only checks per hour, as any run of
  them does; an export is never refused for it. When the service does not run one (the limit is
  reached, a conflicting action is running, the service cannot be reached), the page shows the newest
  result from the user's run history and says why and from when. A tool the organization switched
  off is not run. Each run goes into the run history as a run of its own.
- **Work apps:** when the apps were read, how many are listed and how many need attention; one
  table of every app (those that need attention first), then a block per app (open when it needs
  attention) with the app's card text, the evidence, the step for IT support, the IME record and
  the facts that identify it in Intune (app ID, revision, the MSI product code, the MSIX package
  family, or the Office CSP installation of Microsoft 365 Apps). The Microsoft 365 Apps block also
  has what Click-to-Run reports (version, platform, update channel) and how to run Quick Repair;
  without a Microsoft 365 Apps row, while Click-to-Run Office is installed, these facts close the
  view under "Microsoft 365 Apps on this device". Apps of other users of the device are counted, never listed.
- **Recent actions:** the newest 20 history lines instead of five.

When the apps could not be read again for the report, the page says why and shows the list the
app has, with when it was read.

The page is one file with its styles inside. It contains no script and loads nothing from the
internet, and its own content policy forbids both, so it can be opened from a ticket attachment;
its only links point inside the page.
Like the text report it names the device, the user and the tenant; unlike **Copy details for IT**
it is not made to be pasted where others can read it. It is not part of the support package.

## Repair actions run by the service

These run in the Windows service as SYSTEM. The service enforces the same confirmations the
app asks for and decides what may run at the same time on the device: one action that changes the
device at a time; beside it, and beside each other, up to three reads (the app diagnosis, Check
Windows Update, Check Defender blocks, the disk measurement, the support package); never a read
beside a change it would read in the middle of (the app diagnosis beside Retry, Clear app cache or
Full reset; Check Windows Update beside Repair Windows Update; Check Defender blocks beside Update
Defender definitions; the disk measurement beside Free up disk space; the support package beside
any change; any read beside Sync the clock or Get a new IP address); and up to three runs per
user, never the same action twice. A request that may not start now gets `Busy`, which names the
running action; the app keeps every other tool usable and shows a tool that waits as unavailable,
with the reason on hover (the action it waits for, the tool already running, or three runs of the
user's own). In the window, a run in the service goes on in the background when the user starts
another tool; a button in the footer line, before About, counts the user's runs and waiting results
("● 2 running · 1 result") and opens their list above it, where **Show** follows a run again and
**Show result** shows its result, details and Copy details for IT. Each run's result is kept under its run ID, so
several runs of one user never overwrite each other's result. A
read that is held up never stops the change, and a change never stops a running read: the later
request waits. The user can stop their own disk measurement (Stop on the Analyze disk space
page); a change cannot be stopped halfway. The service limits
each user to 20 device-changing actions per hour (`UserRateLimitPerHour`). A slot is used when
the service accepts the request, also when the run then ends in a cooldown or finds nothing to
do. Every tool except Retry, the support package and the app diagnosis can be switched off by
the organization ([admin guide](admin-guide.md)). Retry is on the app path and, as the first tool
of the group Apps, in For IT support, where its page says how many work apps needed attention at
the last diagnosis and links to them.

![A result with its cards](images/result.png)

### Summary

| Action | Confirmation | Limit | Counts toward 20 per hour |
|---|---|---|---|
| Retry work apps and settings | None | None | Yes |
| Clear downloaded app content | Yes | None | Yes |
| Full IME reset | Yes, plus other sessions | Cooldown, default 1 hour | Yes |
| Check Windows Update | None | 30 per hour, shared with the other read-only checks | No |
| Check Defender blocks | None | 30 per hour, shared with the other read-only checks | No |
| Repair Windows Update | Yes, plus other sessions | Cooldown, default 4 hours | Yes |
| Back up recovery key | Yes | None | Yes |
| Sync clock | None | None | Yes |
| Update Defender definitions | None | None | Yes |
| Free up disk space | Yes, plus other sessions | None | Yes |
| Get a new IP address | Yes, plus other sessions | None | Yes |
| Check my apps | None | 30 per hour, shared with the other read-only checks | No |
| Create support package | None | 4 per hour on a shared device | No |

"Plus other sessions" means: when other users are signed in, the confirmation names how many,
and the action is refused when they cannot be counted or when the organization set
`AllowMachineWideOnMultiSession` to 0. See [Remote sessions and multi-session hosts](#remote-sessions-and-multi-session-hosts).

### Retry work apps and settings

The user's help text: "Asks Intune to check this PC again and retries failed apps. While other
people are signed in to this PC, the apps are retried later by themselves. It affects more than
one app."

- **Changes:** records the current Win32 app state, restarts the IME, clears its app retry
  timers (the `GRS` keys only) and asks Windows for an MDM sync.
- **Never touches:** detection and reporting state; Company Portal stays open.
- **Verified by:** the sync counts only when its session shows in the MDM event log. Once its own
  session has started, the run follows it to its end for up to 3 more minutes; meanwhile the status
  says "The sync has started. Waiting for Intune to answer (up to 3 more minutes)." A refusal
  (HTTP 429) ends the wait at once.
- **Results:** exit 0; also when the sync was queued or throttled (an information result, "completed
  (INFO)"); 2 when the sync could not be verified or the retry timers could not be cleared
  (APPS-NEXT-RETRY as a warning); 1 when the IME is not working or the sync failed. Apps that needed attention before are named once
  (APPS-BEFORE); a download that has not moved for 15 minutes is reported as stuck
  (APP-DOWNLOAD-STUCK).
- **While other users are signed in:** the IME restart and the timer clear are skipped
  (IME-REFRESH-SKIPPED); the result then estimates when the IME retries each failed app by itself
  (24 hours after the failure). The exit code stays 0 when the sync was verified; the log says that
  only the sync ran, and the status says "Sync requested", not "Retry requested".
- **Next:** the status says "Retry requested" until every retried app is proven installed or removed, as assigned. The app
  checks the retried apps once by itself after a successful run.

### Clear downloaded app content

- **Changes:** removes the unpacked app folders under the IME cache (`IMECache`), so the IME
  downloads them again.
- **Never touches:** a folder with a file open in any session, `HealthScripts`, the IME service,
  the Delivery Optimization cache. Links are never followed.
- **Results:** APPCACHE-CLEARED, APPCACHE-EMPTY, APPCACHE-IN-USE (information; a warning and exit 2
  when more folders stayed in use than were removed), APPCACHE-FAILED.
- **Next:** Retry work apps and settings, so the IME downloads again. Use it for a stuck download
  or a failed hash check.

### Full IME reset

- **Before it runs:** the app asks the user to close Company Portal (it waits up to 20 seconds and
  never closes it by force). If Company Portal stays open in any session, the reset stops before it
  changes anything (FULLRESET-PORTAL-OPEN).
- **Changes,** with the IME stopped: the IME's Win32 app state, the status reports it already sent
  (`StatusServiceReports`), the staging and unpacked app content, its policy cache, and Company
  Portal's local app status cache file in each user profile. Then it starts the IME and asks for a
  verified MDM sync.
- **Never touches:** platform script and remediation state, any other file in a user profile.
- **Results:** FULLRESET-DONE; FULLRESET-PARTIAL (exit 2) when a part could not be cleared, for
  example a profile where FSLogix made the package folder a junction; COOLDOWN (exit 69001). A sync
  that was queued or throttled ends with exit 0 as an information result, as for Retry work apps
  and settings.
- **Cooldown:** `FullResetCooldownHours`, default 1. It is set before the wipe and kept even when a
  run is stopped halfway.
- **Next:** the IME processes every assigned app again and reports their state again.
- **The app page after it:** the steps the user took before the reset (Company Portal opened,
  Retry, a handover) end, because their apps' records are gone; until the IME checks in again, the
  page says "The app installer was reset at 14:58. It reads your apps again at its next check-ins,
  usually within an hour. Check again later." instead of counting apps.

### Check Windows Update

- **Reads only:** the last successful quality update and its age, update failures since then in
  plain words, what policies say (an update server, no internet locations, access off, automatic
  updates off, a pause, a deferral and whether Intune or Group Policy sets it), the update
  services' start types, a pending restart and free space.
- **Never:** searches for updates, changes anything or writes a cooldown.
- **Verdicts:** up to date, behind, failing, blocked by policy, services disabled, restart
  pending, low space, no history. A released update that a deferral still holds back is named with
  the day it is offered.
- **Next:** Repair Windows Update is suggested only where it can help: never past a policy, a
  disabled service or a pending restart. For a held-back update, IT can send it sooner (an
  expedited update in Intune).
- **A stopped operation:** 0x80004004 (E_ABORT) means a scan, download or install was stopped
  before it ended, for example by a restart, a shutdown or the user. On a device that is up to date
  there is nothing to do; if it keeps appearing, check again later.

### Check Defender blocks

In For IT support, under Defender & security. It answers "something stopped working and nobody
knows why" on the device itself, without the Defender portal.

- **Reads only:** the Microsoft Defender operational log of the last 14 days, for what blocked or
  only audited: threat detections, attack surface reduction (ASR) rules, controlled folder access
  (an app kept out of a protected folder such as Documents, or from a disk's boot sectors) and
  network protection (a connection to a site or service). A standard user cannot read that log;
  the service reads it.
- **Does not read:** SmartScreen in Microsoft Edge (network protection does not cover Edge;
  SmartScreen does) and the firewall. Every "nothing found" says so.
- **One card per thing that was stopped:** for an ASR rule that keeps a program from starting (an
  unknown download, a child process of Office, a program on USB), the card names that program:
  "c.exe was blocked 4 times ... Started by explorer.exe." For a rule that stops what a process
  itself does (reading the LSA's memory, injecting code), it names the process and its newest
  target. Controlled folder access names the app ("scan.exe was not allowed to change files in a
  protected folder") with the protected folder, as Defender logs it (for example
  `%USERPROFILE%\OneDrive - Contoso\Documents\`; the event does not name the file); network protection names the destination by its host
  name only ("browser.exe could not connect to malware.contoso.example"). Many events of one thing
  are one card, with how often and when last; a detection's card says what Defender did with it
  (for example "Quarantine"), from the action event that belongs to it; when that action failed
  the card is an error with a step for you, as the device may not be protected. At most ten
  cards (those of the last 3 days first, then detections before blocks before audits), the rest
  counted.
- **Now and earlier:** support is about now. The check reads 14 days but warns only about a block
  or detection of the last 3 days (72 hours, so a block on Friday is still a warning when the user
  calls on Monday). The result then names when the newest one was, in local time: "Microsoft
  Defender blocked something today at 19:12. See the details." (or "yesterday at ...", "on Friday
  at ..."). When everything is older, the result is OK: "Nothing blocked or detected in the last 3
  days · 2 earlier blocks or detections in the last 14 days in the details." The details are in parts: **Last 3 days**
  first, then **Earlier (up to 14 days)**, each newest first and each card with its time, then
  **About this check** (the health facts, what is not shown). The events of one rule or threat are
  split over the two parts. An earlier card is information, also a detection whose action failed
  (its text still says so). The exported HTML report shows the same parts with every card of the
  period. The health warnings below keep their own rules.
- **For you, in the card's line for IT support:** the rule's ID, the mode (block or audit), the
  event number, the process's path and the target, which is what an exclusion, an allowed app for
  controlled folder access or an indicator for network protection needs. See
  [Attack surface reduction rules](asr.md) for the rules that matter to Endpoint Toolbelt itself.
- **Privacy:** the user sees the device's events and their own. Events of other users of the
  device, and events that name no user, are counted, never shown; a path in another profile is not
  written, also in its long form (`\\?\`), as a volume path or as a short (8.3) name; only the event
  values the check uses are read, never a command line; a destination is reduced to its host name
  (no path or query, which can carry a token); account names are never shown.
- **Health facts** of an active Microsoft Defender, after the blocks: the last quick scan and the
  last full scan (from Defender's own status, so the many custom scans other software asks for do
  not count); whether real-time protection, the antivirus or the antispyware was switched off in
  the period (events 5001, 5012, 5010; for real-time protection also when it was switched on again,
  5000) and whether it is off now; a change tamper protection blocked (5013, with the setting only
  when it is one of a few real-time protection settings, never another value); a real-time
  protection feature that failed (3002, with Microsoft's step: restart, then a full scan); and a
  failed update (2001, 2003, 2004), which is a warning until a later security intelligence update
  succeeded. "Protection was not switched off in the last 14 days" is said only when the log
  reaches back that far. The configuration change event (5007) is never read: its values can be
  exclusion paths. A good result then reads, for example: "... Last quick scan today 03:34.
  Protection was not switched off in the last 14 days." With blocks or detections the sentence
  stays short and names only a health warning (protection off now, a failed feature, an update
  that did not recover); the other facts are in the cards.
- **Never:** changes a rule, an allowed app, an indicator, an exclusion or a quarantine.
- **Verdicts:** no threat detection and no Defender block; audits only (nothing blocked); blocks
  or detections of the last 3 days; earlier blocks or detections only (OK); the log holds no events (a warning: it may have been cleared); Microsoft Defender
  Antivirus is not the active antivirus (passive or off: its protections do not block, and the
  other product's blocks are not in this log); nothing logged but Defender's status could not be
  read (not shown as "nothing found"); the log could not be read (common when another
  security product replaces Microsoft Defender). When the log reaches back less than 14 days, the
  result says from when it reads.
- **Copy details for IT** adds one line with the counts only: for the period, for the last 3 days
  and earlier, and the time of the newest block or detection in UTC.

### Repair Windows Update

- **Before it runs:** with a servicing restart pending, the app asks for the restart and does not
  start the repair (exit 69002 from the service).
- **First** it diagnoses. A current device is left alone (exit 69003, no cooldown).
- **Then** it takes one route that fits what it found:
  - the transaction log or ghost network adapters: at least 50 disconnected virtual adapters of the
    Azure network drivers, with the matching CBS.log failure;
  - component store repair: DISM ScanHealth and RestoreHealth, then SFC;
  - low space: StartComponentCleanup, then search and install;
  - delivery: the download cache, then search and install;
  - behind: search and install.
- **Download cache:** clearing it stops Windows Update, BITS and Delivery Optimization for a
  moment. It also clears the update database (`SoftwareDistribution\DataStore`) on evidence (a
  0x80248xxx code, or a search that still fails after the cache was cleared); that removes the
  update history on the device. Never done on a shared device or while an update installs.
- **Never:** restarts the device, touches catroot2 or Windows Installer. Stale servicing packages
  are removed only when `WURemoveStalePackages` is 1.
- **Duration:** up to about two hours.
- **Cooldown:** `WURepairCooldownHours`, default 4, kept only when the device was changed.
- **Results:** WU-INSTALLED, WU-RESTART-REQUIRED, WU-POLICY-BLOCKS (report only), WU-NO-REPAIR-SOURCE,
  WU-INSTALL-FAILED, WU-CACHE-RESET-SKIPPED and others; each with a step.

### Back up recovery key

- **Changes:** asks BitLocker to back up the existing recovery passwords of the system drive to
  Microsoft Entra ID. Needs an Entra-joined device.
- **Never:** adds, removes or suspends a protector, and never reads the password.
- **Verified by:** BitLocker's own success event in its management log, within about 30 seconds.
- **Results:** BITLOCKER-BACKUP-DONE; BITLOCKER-BACKUP-UNVERIFIED (exit 2); BITLOCKER-OFF,
  BITLOCKER-NO-RECOVERY-PASSWORD or BITLOCKER-NOT-JOINED (exit 2); BITLOCKER-KEY-LIMIT (exit 1).
- **Key limit:** Entra ID holds no more keys for this device. A retry does not help. Remove old
  keys, and find what creates new ones; the result names automatic device encryption of another
  volume (such as a temporary disk after every start) when the events show it.

### Sync clock

- **Changes:** starts the Windows Time service when it is stopped and asks it to resynchronize.
- **Never:** changes the time source or any time setting.
- **Verified by:** the offset to the source is under 60 seconds afterwards.
- **Results:** CLOCK-OK, CLOCK-STILL-OFF, CLOCK-NOT-VERIFIED, CLOCK-SYNC-FAILED,
  CLOCK-SERVICE-NOT-STARTED.
- **Next:** a clock that stays off points to the time source or the network to it.

### Update Defender definitions

- **Changes:** runs Defender's own update tool from its protected folder, after checking its
  Microsoft signature.
- **Never:** changes a Defender setting, an exclusion or its mode. Changes nothing when Defender is
  passive, in EDR block mode or off (exit 69003).
- **Verified by:** a newer security intelligence version or update time.
- **Results:** DEFENDER-UPDATED, DEFENDER-ALREADY-CURRENT, DEFENDER-UPDATE-FAILED,
  DEFENDER-TOOL-UNTRUSTED.

### Free up disk space

- **Changes:** first the app deletes the user's own temporary files that are older than a day
  (as the user, inside the profile, skipping files in use). Then the service clears the Delivery
  Optimization cache with its own cmdlet and runs DISM `/StartComponentCleanup` (never
  `/ResetBase`).
- **Never:** deletes files itself in a folder a standard user can change.
- **Verified by:** at least 1 MB freed. Every result states the free space before and after
  ("was 41.2 GB before and is 44.9 GB now"). When Windows did not report the free space before
  or after the cleanup, the result says that the space freed is not known, never that nothing
  was freed. When a step did not run in full, IT's step in Copy details for IT says what was
  measured and what each step did ("the component store cleanup stopped at its time limit").
- **Results:** DISK-FREED (a warning and exit 2 when space was freed but a step did not finish:
  "1 GB freed, but the component store cleanup stopped at its time limit"), DISK-CLEANUP-INCOMPLETE,
  DISK-NOTHING-TO-FREE, DISK-NOT-MEASURED.

### Get a new IP address

- **Changes:** renews the DHCP lease of the one physical adapter the user chose, through
  Windows' own WMI method; VPN, Bluetooth and other virtual adapters are not offered. The
  connection on that adapter drops for a moment, for everyone on the device.
- **Verified by:** Windows reports a usable IPv4 address (not 169.254.x.x) within 15 seconds.
- **Results:** got a usable address; still no usable address (the DHCP server did not answer);
  without a renew: a fixed address, an adapter that is off, has no driver or no cable or Wi-Fi
  connection, each with its step.
- **Logged:** the adapter's kind and whether it has a usable address; never its name, an address
  or a Wi-Fi network.

### Measure disk space (behind Analyze disk space)

- **Changes:** nothing. The app scans the drive as the user; for the folders it could not open it
  asks the service for their sizes, in batches of up to 50 folders, one request each. The sizes
  appear batch by batch while the rest is measured, and **Stop** ends the measurement between two
  batches. Between two batches the service is free for any other action.
- **Measures:** only the folders the app names, and of those only a folder the service reaches from
  the drive's root through folders the user may list, without passing a link, and that the user may
  not list itself (or that is another person's profile or the FSLogix profile storage). Any other
  folder gets no size, and the user is not told why, so the answer reveals nothing about it.
- **Speed:** the engine measures below normal priority; in background mode (when the app asks for
  it) at the lowest priority Windows gives a process for its processor, disk and memory use.
- **Limits:** a user may send 100 measuring requests and name 4,000 folders an hour (one
  whole measurement of up to 2,000 closed folders and one more after a new scan), and the
  measurements may take 15 minutes of the service's time an hour; this does not use up the
  limit of the other read-only checks. A request names at most 200 folders, and each
  request has the service's 10-minute limit. A folder without a size after a measurement was
  refused, not reached under these rules, or left when the time ran out.
- **Results:** DISKMEASURE-DONE, DISKMEASURE-CUT (stopped on its time limit), DISKMEASURE-NO-PATHS
  (the folders were not named correctly), DISKMEASURE-NO-DRIVE, DISKMEASURE-NO-CALLER,
  DISKMEASURE-NO-CHECK, DISKMEASURE-NO-SCOPES (Windows refused the read of the profile list or of the
  FSLogix settings, so nothing was measured; the app then scans nothing either).
- **Logged:** counts only (folders asked, measured, not measured, bytes); never a folder name.

## Tools that run as the user

These run in the app with the user's own rights, in the user's own profile. They cannot reach
another user's profile. An organization can hide them, but a user could do the same by hand.

| Tool | Changes | Never | Confirmation | Result |
|---|---|---|---|---|
| Check Microsoft connections | Nothing. Per connection (device management, sign-in, device registration, Delivery Optimization, Outlook on the web) a TCP connection, then one unauthenticated HTTPS request, directly or through the user's proxy and the machine proxy | Sends credentials to the service, follows redirects, logs URLs, headers or bodies | None | "Answered" means a certificate valid for that name and any HTTP answer; for sign-in, the public OpenID document |
| Refresh work account sign-in | Asks Windows to renew the sign-in token (`dsregcmd /refreshprt`) | Signs anyone out | None | The token's update or expiry time moves within 60 seconds |
| Reset sign-in cache | Empties the user's cached work account sign-in (the token broker's accounts). Word, Excel, PowerPoint, Outlook, OneNote, Access and Teams are asked to close first and get 20 seconds | Ends an app by force | Yes, then "Close open apps first" | Done; most files still in use; nothing there; apps still open or cancelled |
| Clear Teams cache | Empties the new Teams' local cache. The app never closes Teams on its own: while Teams runs, the user quits it and chooses **I quit Teams, continue**, or chooses End Teams for me | Other Teams folders | Yes; a call or meeting ends | Done; still open or most files in use; not installed or no cache; cancelled |
| Reset Company Portal data | Resets the Company Portal app's data, which signs the user out of Company Portal | Removes installed apps; closes it by force | Yes, then the close question | The in-box reset command's result |
| Reset OneDrive | Runs OneDrive's own `/reset`, then starts OneDrive again if it did not | Deletes files; claims that files sync or that the reset worked (OneDrive starts again also after a reset it could not do, and says so only in its own window); starts a second OneDrive while the reset still runs | Yes | OneDrive runs again; whether it syncs shows later. A reset still running after 2 minutes stays "Reset requested" without a restart claim (`restart=not-observed`, history code 5). Only a OneDrive that started after the reset counts as restarted; when the OneDrive from before the reset still runs, the reset did not take place: "Not reset" (`restart=old-running`, history code 6) |
| Start Word, Excel, Outlook (classic) or PowerPoint in safe mode | Starts the app with the documented `/safe` switch | Closes an open app; starts it a second time | None | From the problem page, the user's answer: "works in safe mode" (points to an add-in or a setting, not proven) or "also fails in safe mode" (points to an Office repair). From For IT: "Start requested" |
| Bring my window back | Moves the one window the user picks onto a screen that is connected now, or brings a visible one to the front | Moves other windows; logs window titles | None | The window lies wholly on a current screen. When Windows refuses to bring a visible one to the front, the result says it may still be behind other windows (`front=refused`, history code 7) |
| Check compliance settings | Nothing. Shows the enrollment and last sync, BitLocker, Defender with the firewall, Secure Boot and the TPM, and the Windows version with a pending restart | Gives a compliance verdict | None | The device cannot see the compliance verdict or a Conditional Access reason; it points to Company Portal's Check status |
| Log viewer | Nothing. Opens the log viewer in a window of its own (below) | Writes, moves or deletes a log file | None | None |

### The log viewer

**Log viewer** in For IT support (group Logs) opens a log reader in a window of its own, beside
the main window. It reads a log file, so a separate log tool is not needed on the device, and it
changes nothing. The shortcut **Endpoint Toolbelt Log Viewer** in Start, and **Log Viewer** in the
install folder, open it alone, without the main window (`EndpointToolbelt.exe /logviewer`).

- **Which logs.** The list at the top holds the logs of the Intune Management Extension
  (`%ProgramData%\Microsoft\IntuneManagementExtension\Logs`), of app installations
  (`%WINDIR%\Logs\Software`, where many install scripts write), of the Configuration Manager client
  (`%WINDIR%\CCM\Logs`) and Endpoint Toolbelt's own run logs, newest first. Above them, **Recent files** holds the last 10 files you opened with **Open a
  file**, a drop or Open with, newest first; only files on a fixed local drive are kept there, a file
  that is gone is left out, and **Clear recent files** empties it. **Open a file**
  (Ctrl+O) opens any other file, a saved event log (`.evtx`) or a package, a path typed in the
  list and Enter opens that file, and a file dropped on the window opens too. **Show in folder**
  opens its folder in File Explorer with the file selected (the package, for a file inside one); it is
  off until a file is open, and for a merged timeline.
- **Which layouts.** Configuration Manager's layout (the Intune Management Extension and many
  installers write it too): the time, the component and the type of every entry, also an entry
  whose text runs over several lines. Fields in brackets followed by `::` (`[date time] [section]
  [component] [type] :: text`, as written by many install scripts). Endpoint Toolbelt's run logs,
  with their findings and changes. Any other text: a date and time at the start of a line are
  read when there are, a line that starts with a space (a stack trace) belongs to the entry above
  it, and a line is marked as an error when a word in it starts with error, fail or fatal, or it
  names an exception, and as a warning when a word starts with warn. The status line says which
  layout was read.
- **Formats of their own.** Logs with a documented line layout are read by their own rules, with
  their own time, type and component: Windows Installer verbose logs (Return value 3, Error
  numbers and the engine's exit code), CBS and DISM, `setupact` and `setuperr`, the converted
  WindowsUpdate.log, `setupapi.dev.log` (its `!!!` failures and `!` warnings), FSLogix, the new
  Teams, WinGet, Defender's MPLog, the Edge and WebView2 installer, Microsoft 365 Apps
  Click-to-Run, IIS and other W3C logs, JSON lines, CSV and tab-separated tables, and registry
  exports, also the dump `mdmdiagnosticstool` writes without a header (one entry per value, its
  key as the component). A table takes each row's time from a
  column named for it (such as `Time`, `Timestamp`, `TimeGenerated` or a name ending in `Utc`, or a
  `Date` and a `Time` column together), only when the cell holds a year-first date and a clock time,
  so a row of a table can be merged with other logs on one timeline. Every time says what it is measured in:
  UTC, an offset, or local time (where the date comes from the file's name or time, the entry says
  so). A log of another vendor whose layout is not published is shown as written, with its codes
  explained, and the status line says so. A file that is not text (a trace, an encrypted or
  binary vendor log, a cabinet) is named with what opens it, never shown as text.
- **Saved event logs.** An `.evtx` file shows one entry per event, in this PC's time zone, with
  its ID, its provider and its own fields under it. The fields are the evidence: the text Event
  Viewer renders needs the writer's message files, which another PC may not have. At most 200 MB
  (one opened from a package: see the known limit under Packages)
  and 50,000 events are read.
- **Packages.** A Toolbelt support package or an MDM diagnostics package (`mdmdiagnosticstool
  -zip`) opens with four checks first, each with the lines that prove it and a line that names
  the evidence it read and the evidence the package lacks: **Enrollment** (dsregcmd's join state,
  the signed-in user's registration and sign-in token from `dsregcmd_status_user.txt`, the Intune
  enrollment key, the second key Windows makes beside it for declared configuration (the same
  management, so it is not counted as a second Intune enrollment), the number of other enrollment
  keys, enrollment errors, a failed device authentication in dsregcmd, errors of
  the device's own sign-in (a Problem only while dsregcmd does not show device authentication
  working with a sign-in token; errors from before dsregcmd ran are then named as earlier), the other sign-in errors grouped by their AADSTS code as
  information, and the MDM certificate the package's own
  diagnosis measured), **Autopilot and ESP** (the Enrollment Status Page's tracked items, the
  profile, the Autopilot and provisioning event logs, and the settings key of Windows Autopilot
  device preparation), **Policies** (settings that failed to apply
  in the 7 days before the package was made, without the ones Windows fails on every device (among
  them the page status of device preparation, `DevicePreparation/PageStatus`, which Windows tries to
  report at every sync, long after the setup);
  Microsoft 365 Apps installs and Windows Hello settings on a device that cannot use it are
  counted apart; a failed setting on a policy path counts as failed also when its name is not in
  the event, a failed command of a type the check does not know is a WARNING, the warnings of those
  days are listed by kind, and app installs
  are judged by the app diagnosis, not as policy activity or failure) and **Sync** (in each event
  log file the newest sync session whose end can be paired with its start, for the device's own
  Intune enrollment, and of those the newest by time, with the result its end event reports,
  throttling or a queued retry after it, and a newer session that did not finish or overlaps
  another; throttling before a later successful sync is over and only named; a newest session
  that the service throttled (`0x801901AD` in that same session, often ending with `0x82AC000B`,
  a code Microsoft does not describe) with a retry Windows queued after it is OK as information
  when a session of the same enrollment succeeded in the 24 hours before, with that time, and a
  WARNING without one; a failure without throttling in the same session stays a PROBLEM, and the
  live diagnosis and the App check follow the same rule; the sessions of the
  declared configuration enrollment are judged beside it, a WARNING when the newest failed; when the
  times cannot tell which session is newest, Sync is NOT PROVEN). A check
  says OK only on positive evidence: a cached Autopilot profile or a log without errors is not
  enough. Policies needs dated activity on a named setting in those 7 days; Autopilot and ESP
  needs every tracked item completed and no skipped phase, and is NOT PRESENT when the device
  tracks no setup and its logs have no errors, as on a device that has been in use for a while. A
  device set up with Windows Autopilot device preparation, which has no Enrollment Status Page, is
  named as such and stays NOT PROVEN: required apps outside its setup list install after the
  desktop appears and Company Portal shows their progress, so each app's own result is in the app
  list. When its key says so, the check adds that Company Portal has not opened the setup status
  by itself yet. When the key keeps a failed setup, the check says so, with the error code and
  the day when those can be read with certainty: as information, and as a PROBLEM only when the setup
  ended less than a day before and its page is still shown. Known limit: device preparation is recognised only by values on the key
  `HKLM\SOFTWARE\Microsoft\Provisioning\AutopilotSettings\DevicePreparation`, which Microsoft
  does not document. When that key is empty or missing (for example after its values were cleaned
  up, or with device preparation without desktop onboarding), the device is treated as one without
  device preparation, as before. The log viewer sees the key only in a package that holds it, such as
  the registry dump of the MDM diagnostics. A failed tracked item or an error in the logs is still a PROBLEM. It says WARNING when the area works
  but needs a look (several active Intune enrollments, no sign-in token, ESP items still in progress,
  throttling after the newest sync), NOT PROVEN without the evidence or when part of it could not be read (an event log
  cut at its limit or refused part way, unreadable events, a cut or unreadable registry export or
  dsregcmd output, a refused copy of one of those files, a file with a card's name that is not of
  the format the card reads, a package with more files than are
  listed, an MDM diagnostics package that is not readable), NOT PRESENT for an area the device
  does not use, and LEFT OUT when the package left that part out. A problem the package's own diagnosis measured
  is never hidden. Only WARNING and PROBLEM show as a warning and an error in the list; the other
  states are information. What could not be read is written out on the first check it concerns, and
  the next checks point to it. Who wrote the events cannot be checked in a package. A Toolbelt support package
  then shows **Apps and items judged on the device**: one entry per app or item the package's own
  diagnosis (`diagnosis/analysis.json`) judged, those that need attention first, each with its
  state (such as FAILING or RESOLVED), the error codes with their meaning, the attempts, the
  detection rules of an app that installed but is not detected as checked on the device (what each
  looks for, what the device holds, and keys or paths that differ by a typo or sit in the other
  registry view) and the next step. These are the verdicts Endpoint Toolbelt made on the device;
  the viewer adds none of its own. For a Win32 app, Enter opens the package's `AppWorkload.log`
  (else `IntuneManagementExtension.log`) with the app's ID searched. A package without that
  diagnosis, such as an MDM diagnostics package, says so in one line. Below that are the
  package's files with their formats, and a note when `NotAdded.txt` names what the package could
  not add: Enter or a double-click opens one in the viewer (a file the package refused is listed
  but not opened), and Back to package (Alt+B) or Backspace comes back to the package's list
  (usually at the file's row; from an app's row or from a log that apps' rows also open, it can be
  the first row that opens the same log). Known limit: a file opened from a package is read up to its first 32 MB. A longer text
  file then shows only its start, without saying so, and a saved event log larger than 32 MB may
  not open or may miss its later events (the four checks still unpack the event logs they use
  whole, up to 200 MB, and read up to 50,000 events of each). Unpack the file in File Explorer and open it on its own: a saved event log then
  opens up to 200 MB, a text file in parts of 32 MB. The package is read in memory within limits (500 files and 400 MB together with the
  MDM diagnostics package inside it, 100 MB a file, 200 MB a saved event log, no file that unpacks
  to more than 100 times its size, no package that declares more than 2,000 files); a file whose
  name climbs out of the package, names a stream, is a link or clashes with another file's name
  is listed but not read. Only an event log is written to disk, under a generated name in a new
  folder in the user's temp folder that only this user can open, and deleted as soon as it is
  read. If the app stops while a package is read, a folder named `EndpointToolbelt-` and a random
  name can stay in the temp folder; it holds only copies of that package's event logs and can be
  deleted.
- **Reading.** One row per entry with its time, its type in a word and a colour (INFO, WARNING,
  ERROR, OK), its component and its first line. **All**, **Warnings and errors** and **Errors**
  show those entries with their count. The search (Ctrl+F) keeps the entries with all its words
  (in any line, the component or the ID); `OR` between words keeps either, `-word` leaves entries
  with it out, quotes keep a phrase, `component:`, `type:`, `id:` and `line:` look in one field,
  and `/pattern/` is a regular expression; Esc empties it. **Hide known noise** (on by default)
  hides lines the Intune Management Extension writes as errors or warnings on healthy devices too,
  with their count; the entry says why such a line is noise. **First error** chooses the first
  error the list shows, F8 the next one and Shift+F8 the one before. The entry you select is shown
  whole below the list, with its date, time, type, component and line number, and what each error
  code in it means; drag the bar between them for more room. Ctrl+C copies the selected entry,
  **Copy shown entries** copies the rows as the viewer shows them, and **Copy proof for IT** copies the
  errors and warnings the list shows (Shift: the selected entry alone), at most 200, each as its
  original lines in the file with the line number (an event or a package check as read from its
  fields, and it says so), under the file's name, the time the entries cover, the clock the times
  are in, and what the view leaves out (filter, search, hidden noise, the part of the file not
  read). The status line says when another program held the clipboard and nothing was copied.
  Nothing is masked: the proof stays in the organization, and IT needs the IDs in it. The search
  runs in the background and a new one replaces it; it reads at most 1,000 characters, 32 words
  and patterns of 300 characters, and stops with the reason when a pattern takes too long on one
  entry or the search takes more than 3 seconds; the status line and the proof then say the
  result is incomplete. A search that ran while new lines came in is matched again for them.
- **Finding and moving.** With **Find, keep all rows** on, the search marks the entries it finds
  with an arrow and keeps the others in view; F3 goes to the next match and Shift+F3 to the one
  before, and the status line says which match of how many. Without it, F3 steps through the rows
  the search keeps. **Go to** (Ctrl+G) takes a line number, a time (`HH:mm:ss`) or a date and time
  (`yyyy-MM-dd HH:mm:ss`) and chooses the first entry shown at or after it. Ctrl+B puts a bookmark
  (a star) on the chosen entry or takes it off; F2 and Shift+F2 go to the next and the earlier
  bookmark. The chosen entry says how long before or after the
  entry above it and the nearest bookmark above it it was written, in the log's own clock; entries
  in different clocks are not compared.
- **Highlights.** **Highlight** keeps rules of a search (in the search's own words) and a colour
  (red, orange, green, blue or purple), at most 50; an entry the first matching rule finds gets
  its colour (each colour shows a swatch; **Move up** and **Move down** set the order), also in the technical log of a run, and a screen reader hears the colour first.
  Each rule gets its own time limit; when one runs out, the rows after it are not coloured and the
  status line says so. The rules stay for this user.
- **Tabs and a timeline.** Every file opens in a tab of its own, at most 16, with a close button
  (Close this tab) from the first file on; closing the last one shows "No log is open". Ctrl+Tab and
  Ctrl+Shift+Tab move between them, Ctrl+W closes one, **Merge tabs** shows from two files, and several files dropped on the window at
  once open as tabs. A tab keeps its part, encoding, filter, search, Find mode and bookmarks.
  **Merge tabs** puts the open logs and saved event logs on one timeline, ordered by their moment
  in UTC (a time in local time is taken as this PC's time, an entry without a time stays after the
  entry above it); a bar above the list
  says how many logs it holds, with **Back to tab**; **Copy proof for IT** then names the log of each entry and gives that log's own lines; each entry names its log before its component, the newest 32 MB of each log is
  read, two logs with the same name are numbered, the timeline follows new lines while **Follow
  new lines** is on, and F5 puts it together again. Ctrl+W goes back to the tab, and closing a tab
  puts the timeline together without it, its bookmarks still on their entries (with one tab left, that tab comes back as it was). Packages and `.gz` logs are not merged; the status line
  names them and what each log brought in. When the viewer is opened without a file, it opens the
  tabs of the last time again in the background, with their bookmarks, as far as the files still
  exist on a fixed local drive and are not reached through a link; a file opened meanwhile goes
  first. A package is not unpacked by itself, also when its tab comes to the front later: the middle
  of the window says so, and F5, **Open this package** or opening the file opens it. The tabs, the
  recent files and the rules are kept in `logviewer.txt` in
  `%LOCALAPPDATA%\EndpointToolbelt`.
- **More files.** A `.gz` log (a rolled-over log kept compressed) opens unpacked, up to 32 MB, and
  is not followed. A structured log's last record is shown also when the file does not end with a line
  break. The status line names the text encoding; **Encoding** reads the file again as UTF-8,
  UTF-16 LE, UTF-16 BE or the system's code page when the text looks wrong.
- **Following.** With **Follow new lines** on, the viewer reads the lines a program adds while the
  file is open, once a second, and stays at the end when it was there. A log that is emptied or
  replaced, also by a longer one (a log that rolls over), is read again from its start. Each read
  takes at most 32 MB: when a log grows faster, the middle is passed over and the status line says
  how much. A line without an end is shown in parts of 1 MB, and at most a million lines and 64
  million characters are kept, the oldest let go first; bookmarks stay on their entries. F5 reads the file again.
- **Limits.** The file is opened for reading and shared, so a log in use opens. A file larger than
  32 MB is read from its last 32 MB and followed; **Part** reads any earlier part of 32 MB, which
  is not followed. A part starts at a whole line, and in a table at a whole record, with the
  table's header from the file's start; a table record that starts in a part is read to its end
  there, also past the part's end, and a line or record cut at the part's end is named. Line numbers are
  the file's own in every part. A
  log this account may not read (some logs can be read only by an administrator) says so. The
  text's encoding comes from its byte order mark; without one UTF-8, or the system's code page
  for text that is no UTF-8.
- **Open with.** The installation adds the log viewer to **Open with** for `.log` and `.lo_`
  files in File Explorer. It does not take the place of the program that opens `.log` files
  (usually Notepad): a user chooses it as the default in Open with, or an organization sets it
  in its default app associations (the program ID is `EndpointToolbelt.LogFile`). On a device
  where no other program opens `.log` files, Windows opens them in the log viewer, and so does
  **Open log as text file**. Opened this way, the log viewer starts alone, in a
  process of its own, as the signed-in user.
- **The technical log of a run.** **Open in a window** next to **Open log as text file** in View details
  shows the technical log of the result in this viewer, larger and beside the main window, with
  the filters of a run (**Findings** and **Changes** too), and says on top when the run ran in
  local time, that it still runs, or that its end is not known. It follows the result shown, also a run
  that is still going on.
- **Switched off.** The policy name `OpenImeLogs` in `DisabledTools` switches the log viewer off:
  For IT support hides it and Open with says that the organization switched it off.

## Read the app diagnosis

"An app from Company Portal won't install", "Check my apps" and "Review affected apps" run the app diagnosis in
the service. It is read-only: no sync, reset, timer change or restart. It reads what the IME
recorded for each app of the device and of the signed-in user (never another user's apps), how
far each app's newest attempt got in the IME log, and the IME's own next retry. It also lists MSI
and MSIX line-of-business apps from the MDM stack's record, Microsoft Store apps, and Microsoft 365
Apps as the Office CSP installs it.

The status line after the diagnosis (and after the post-check of Retry work apps and settings)
follows the same rule as Home's title: it is a WARNING only when an app needs a step from the user
now. When no app that needs attention asks the user for a step (it needs IT support, is only
offered in Company Portal, has a connection check that is switched off, or waits for the IME's next
attempt), it is a calm line without a result word ("1 work app needs attention. Nothing for you to
do now."). A diagnosis that could not run keeps its warning. The result cards keep each app's own
severity for IT support; the run's word in Recent runs and the running list follows the status
line, so a calm run shows "Nothing for you to do" instead of WARNING. **Show my apps** next to View
details opens the list of apps that need attention from any other page.

### Microsoft 365 Apps

Intune installs Microsoft 365 Apps through the Office CSP on the MDM channel, not through the IME.
The app list shows one row for the device, named "Microsoft 365 Apps", from the installations the
Office CSP recorded on it (`HKLM\SOFTWARE\Microsoft\OfficeCSP\<id>`), each judged from:

- the installation's `Status` and `FinalStatus` (Microsoft Learn, "Office CSP": 0 succeeded, 997 in
  progress, every other status a failure from Microsoft's table; FinalStatus 70 succeeded, 60 failed);
- whether Click-to-Run has every product the configuration adds (`ProductReleaseIds`), and its version;
- the failed MDM commands on `./Vendor/MSFT/Office/Installation/<id>` in the MDM admin log, last 7 days.
  An Add (or "Replace or Add") that the device answers with `0x82AA0002` is not counted: it means the
  node already exists, the answer to an Add of an installation the device already has (Windows logs
  the same answer for other CSPs). The card names how many there were, as no failure.

When the device has more than one record (for example two Microsoft 365 Apps apps or assignments in
Intune), one record decides the row. Office is installed when an installation succeeded and
Click-to-Run has its products. A failed record counts as a duplicate when Office is installed and
Click-to-Run already has every product that record adds; any other failed record (a removal, or one
that adds a product Click-to-Run lacks, such as Visio or Project added later) stays a failure. The
row is decided by, in this order: Office installed when no failure is left; a record that runs and
was written in the last 24 hours (an older one is stale); a failed installation; a failed removal;
a stale running record; one that succeeded. The other records are listed in the card's facts and in
Copy details for IT. A failure beside installed Office says that Office itself is installed.

| Record | Card | Step |
|---|---|---|
| Succeeded | Installed, with the version | None |
| Succeeded and Office installed, while another record that adds nothing new failed (such as 17002) | Installed; another Microsoft 365 Apps installation from Intune failed; Office itself is not affected. Info, not a warning, and not counted as needing attention | Copy details for IT (the user need not act): check for two Microsoft 365 Apps apps or assignments in Intune and remove the one that is not needed |
| Succeeded and Office installed, while another record runs | Installed, with a note that another installation runs | None |
| In progress (997) | Being installed | Wait |
| Failed, with a status from Microsoft's table | The status's name and meaning | Per status: open Office apps (17006), another installation running (17003), canceled (1602) wait; the download of the Office Deployment Tool (1460) leads to Check Microsoft connections; the Click-to-Run client that does not start (17000, 17001) to a restart; the others (such as 1603, an MSI Office or the other architecture installed) to Copy details for IT with the cause to check. When another record failed too, IT is also asked to check for two apps or assignments |
| Succeeded, or running again with Office already installed, with at least 3 failed commands on the installation in 7 days that go on (the newest in the last 24 hours, the first at least 12 hours before it) | "Intune sends the installation again": Office is installed, Intune sent the installation again and the device answered with an error (how often, the newest); Intune may then show it as pending | Copy details for IT: check the Microsoft 365 Apps assignments (one app for both device and user, or two apps with different configurations) |

The card's facts add the installation's id, the version installed and, when there were any, how
often the installation was sent again with an error and between which times. The configuration XML
is read for its product IDs only and never shown. Retry work apps and settings does not retry it:
the IME does not install Office. These commands no longer count as failed settings under
Work settings; the device report names their number there, "judged with the work apps".

### States and steps

Each app has one observed state and at most one next step.

| Observed state | Meaning |
|---|---|
| Awaiting evidence | The IME is still on it, a restart is needed, or a step was taken and no newer record exists yet (never for an app installed but not detected: a step on the device does not change that) |
| Not installed (available) | Assigned as available (Intune's term) and not installed: it installs when the user chooses Install in Company Portal |
| Installed | Installed and detected |
| Removed | Assigned for removal and proven absent |
| Failed | The newest attempt failed, with its code |
| Unknown | The record cannot be trusted or matched; handed to IT |
| Not applicable | The IME says the app is not meant for this device |
| Not installed (as assigned) | Assigned to be removed, or only a dependency, and not on the device. An uninstall assignment without that record ("removal not confirmed") stays Unknown |

| Case | Step |
|---|---|
| Installed but not detected (0x87D1041C) | Copy details for IT: the package or its detection rule needs a check; a retry repeats it. Each detection rule is checked on the device (below) |
| Installed but not detected, while the installer ended with success within 5 seconds of its start, nothing any of its rules looks for exists (no similar name either, the search not cut short), and not even the folder or key each registry and file rule looks in | The same step; the text asks to check that the package and its install command are complete |
| Intune does not detect an installed app (an install of the same revision ended well and a detection run after it still did not find it) | Copy details for IT |
| Download error | Check Microsoft connections, and Retry work apps and settings with a warning that it retries every failed app |
| Install failed | Retry work apps and settings, with the same warning |
| Install canceled (exit code 1602, 0x80070642): "The installation was canceled before it finished" | Retry work apps and settings |
| An Intune code (0x87D...) that Microsoft does not document: "Intune reported an error that Microsoft does not describe (0x...)" | Copy details for IT, not Retry; the IME logs in a support package show what happened before it |
| Retry planned by the IME | Wait; the estimated time is shown, only for an app assigned as required. An available app gets no retry time: it is installed again from Company Portal. Where the device does not record how the app is assigned, the card says that when the next attempt comes is not known |
| Available app that failed, or not installed | Open in Company Portal |
| Restart needed | Restart |
| Blocked by a dependency | The dependency is named as the cause only where the device records the link. Otherwise the card says that an app it depends on blocks the install and lists the failing apps of the same scope that may be it, marked "not confirmed" |
| Requirements not met | Copy details for IT, with a plain sentence |
| Removal failed | Retried like an install; the same failure after Retry goes to IT |
| MSI line-of-business app | Identified by product code; never Retry, no Company Portal link |
| MSIX line-of-business app | Identified by package family name; the AppX error code decides the step; never Retry |
| Microsoft 365 Apps (Office CSP) | Identified by its Office CSP installation; the CSP's status decides the step; never Retry (see Microsoft 365 Apps above) |
| Store app | Marked "Store"; the WinGet code in plain words decides the step |
| An unknown state, two apps of one name, an app that is not in the list, the service offline or too old | Shown as uncertain, with Copy details for IT |

An app's card also shows evidence that is not its verdict: an earlier version's failed attempt,
the last detection-script run (64-bit or 32-bit, exit code, whether there was output; never the
output), the revision with the day the device last checked it, and the full app ID.

### Detection rules of an app installed but not detected

For an app that installed but is not detected, the diagnosis checks each detection rule on the
device, read-only, as the service (SYSTEM). The rules come from the IME's own policy list in its
logs (the newest of the last 7 days); the card says when that list was logged. One sentence per
rule, such as:

```
Rule 2 of 3 fails: registry HKLM\SOFTWARE\Contoso\DetectionRule\ContosoNotes (exists): the key does
not exist; a similar key exists: HKLM\SOFTWARE\Contoso\DetectionRules\ContosoNotes (1 typo).
```

- **Registry**: HKLM only, in the registry view the rule's 32-bit setting asks for; the same key in
  the other view is named. Exists, does not exist, string, integer and version, with the operators
  =, <>, >, >=, < and <=. An integer rule on a REG_SZ value compares the number in it and says so.
  A rule on HKEY_CURRENT_USER is "not checked: a per-user rule".
- **File or folder**: environment variables as the service has them; for a 32-bit rule on 64-bit
  Windows the path a 32-bit process sees: %ProgramFiles% is %ProgramFiles(x86)%, the Windows
  folder's System32 is SysWOW64 (not catroot, catroot2, DriverStore, drivers\etc, LogFiles and spool,
  which WOW64 does not redirect), and Sysnative is System32. Exists and version are compared; other file rule
  types are "not compared". A path through a link is not followed, and a path in the user's own
  folders is a per-user rule, not checked.
- **MSI**: Windows Installer's state of the product code and its version.
- **Script**: never read or run; its last run in the IME log stands for it.

Where a key, path or value name does not exist, similar names that do exist are listed, best
first: at most 2 typos per name (1 for a name of 4 characters or fewer), 4 in all, at most 5. They
are names only, never data; a value is shown only where the rule compares that exact value. The
search stops after 2 seconds per app or 400 listings, so a list can be incomplete. The card counts
the rules checked, passed, failed and not checked ("3 rules of 4 checked: 2 pass, 1 fails, 1 not checked."),
says that none fails only when every rule was checked, and shows
the failing rules, and Copy details for IT carries all of them. In a support package they are in
`diagnosis/analysis.json` (`detectionRules`, see [diagnosis-contract.md](diagnosis-contract.md))
and in `Diagnosis.html`.

When the IME's logs hold no policy list with the app, the card says "no policy list of this app" and
checks no rule. For an app offered in Company Portal (available, not required) this is normal: the
IME logs an available app's rules only when someone installs it from Company Portal. The card then
adds that the IME still checks the app's detection at every check-in, so once the rule is fixed in
Intune the app shows as installed after the next check-in, without installing it again. To check
the rules themselves, read them in the Intune admin center (the app's Detection rules) and compare
them with the device.

### Exit codes and phases

- A Win32 app's code 0x8007xxxx is shown as the installer's exit code: `exit code 1603, 0x80070643`.
  Windows' text for the same number is never used, because it means something else.
- An exit code in PSAppDeployToolkit's range (60000 to 68999) is named as such, with a step for
  IT to read its log.
- Of the Intune Management Extension's own codes (0x87D...), the app explains only those
  Microsoft documents (0x87D1041C and 0x87D300C9). Any other is said as a code Microsoft does not
  describe, without a guessed meaning.
- The phases of the newest attempt are download (with bytes), hash check, unpacking, install
  (with its exit code) and detection after the install. A download whose byte count has not moved
  for 15 minutes, or a hash check or unpacking without a further line for 30 minutes, is stuck.
  This is measured against the newest log line, not the clock.

### Old records

A record older than seven days for an app that needs attention is called out of date and handed
to IT. An **available** app whose record is older than seven days says it may be out of date and keeps
**Open in Company Portal** as its step: opening Company Portal makes the IME fetch the user's apps
again, which renews the record. On shared and virtual desktops this is common.

### Apps that are no longer assigned

The Intune Management Extension keeps the record of a Win32 app on the device after the app's
assignment is removed, and Intune documents no cleanup of it. Endpoint Toolbelt calls such a
record "No longer assigned to this device" or "No longer assigned to you" only on proof from the
IME's own check-ins:

- every check-in for the required apps of that scope (the device, or the signed-in user) after
  the record last changed came in whole, without a failure, and without the app in its policy
  list, also not as a dependency or a superseded app;
- those check-ins span at least 8 hours, and the newest is at most 8 hours old.

Only apps assigned as required, and dependencies, are checked; available and uninstall
assignments never are. Anything short of that proof leaves the record as it reads. The card and
Copy details for IT name the first and the last of those check-ins. The app gets no step, and
nothing is changed or removed: a removed assignment also leaves the app itself installed.

On the app page these apps are not counted among the user's work apps ("Your 4 work apps"). Where
the page lists every app (while no app needs attention, and in All apps) they are in a group at
the bottom, "No longer assigned (3)", collapsed until opened; a search lists them with the other
matches. When an app in use and an old record share a name, the app in use shows its name alone
among the work apps and the old record keeps the start of its ID in the group; where both show in
one list, as in a search, each keeps the start of its ID. The device report, the support package and Copy details for IT list every app as before.

In a support package the Apps tab and `Win32AppState.csv` show `NOT-ASSIGNED` in the Verdict
column. The engine log has one line per diagnosis with the number of check-ins found per scope
and the number of records marked (`EndpointToolbelt:APP-ASSIGNMENTS`). If that line shows no
check-ins on a device that does check in, the IME writes its check-ins differently there, and no
record is marked.

### The post-check

After a step taken from an app (Retry work apps and settings, Check Microsoft connections, the
advice to restart, the app's Company Portal page, Copy details for IT), the app shows it as
"awaiting evidence" with **Check this app again**, which runs the same read-only diagnosis.

| A later diagnosis finds | Result |
|---|---|
| A newer record of the same app (ID, scope, revision) that says installed and detected | App installed, with the diagnosis and the record time. For an uninstall assignment: a newer record that says the app is not on the device, "App removed" |
| A record that now says installed and detected though its time did not move | App installed ("though its record still carries the time ...") |
| An unchanged record | Still awaiting evidence; an app installed but not detected keeps its own finding instead ("Still not detected": its package needs fixing in Intune). Before a later diagnosis it awaits evidence like any app |
| A newer failure | Failed, with the new code; the same code after Retry goes to IT |
| The app gone, listed for another scope, a new revision, two matching records, a record older than the step's failure, or an assignment whose intent changed | Unknown, with Copy details for IT. On a shared device the device's and the user's records of one app are compared each with its own scope |

The absence of an error is never taken as success. Steps are kept per user in
`%LOCALAPPDATA%\EndpointToolbelt\remedies.json` (the newest 100 of the last 30 days); a step
older than seven days is history and no longer shown.

After Retry work apps and settings the status stays "Retry requested" until every retried app is
proven installed or removed, as assigned; "Done" only then and with clean health checks. A run whose IME restart and timer
clear were skipped for other signed-in users (IME-REFRESH-SKIPPED) says "Sync requested" and
records no step for the apps, because none was retried.

## Read the support package

The app saves the package to the user's Downloads folder as `Toolbelt_yyyyMMdd.zip` (the user's
local date); a second package that day is `Toolbelt_yyyyMMdd-1.zip`, then `-2`, and so on.
Collecting takes up to about 15 minutes for the MDM diagnostics. On a shared device each user can
create at most 4 per hour; on a single-user device there is no limit, and it never counts toward
the 20 actions per hour.

### Contents

| Entry | What it is |
|---|---|
| `PackageIndex.txt` | What was taken, cut and left out, with sizes. Start here. |
| `NotAdded.txt` | Added by the app only when something it should add is missing, such as the device report: what is missing. The result then says the package is incomplete |
| `Diagnosis.html` | Added by the app: the device's and the user's diagnosis as one page to open in a browser, made from the two entries below |
| `diagnosis/analysis.json` | The device diagnosis as SYSTEM: the device's IDs, what could not be collected, a verdict per area (join, IME service, MDM certificate, last sync, BitLocker, TPM, Secure Boot, firewall, clock, free space, pending restart) and the failed Win32, MSI and MSIX apps, remediations, Enrollment Status Page items and configuration settings |
| `diagnosis/user.json` | Added by the app: the user's sign-in token, Windows Hello and the device management connection through the user's route, from the app's last health check; never the user name |
| `MDMDiagnostics.zip` | The MDM diagnostics for device enrollment, provisioning and Autopilot (`mdmdiagnosticstool`), without the IME logs, which are in `IMELogs` |
| `IMELogs/` | The IME logs by the rules below |
| `dsregcmd_status.txt` | `dsregcmd /status` as SYSTEM, device sections only |
| `dsregcmd_status_user.txt` | `dsregcmd /status` in the user's context (added by the app; names the user and the computer) |
| `HealthReport.txt` | The device report, made for this package just before it, with the diagnosis in short at its end; never an older copy |
| `history.log` | The user's action history |
| `IntuneState.xlsx` | The tables below, as tabs |
| `Win32AppState.csv`, `MsiApps.csv`, `MsixApps.csv`, `Remediations.csv` | The same data as plain CSV; the MSI and MSIX files only when there are records |
| `EndpointToolbelt/` | The Toolbelt's engine and service logs (current and rolled-over copy) |

App state and remediation results cover only the device and the requesting user. Other users
appear only as counts. The user is written as `User:` and the first eight characters of the Entra
object ID; in the copied service log other users' SIDs and runs are removed, and the engine log
keeps only the requester's own runs. Remediation scripts and their output are never read.

### Read the package without tools

Extract the ZIP and open `Diagnosis.html` in any browser. The page runs no script and loads
nothing from elsewhere. It shows:

- **Overview:** how many areas are a problem, a warning, OK, or unknown or not collected, how many
  issues are still open, and what needs attention, problems first.
- **Areas:** every area of the device (read as SYSTEM) and of the user (read by the app in the
  user's context) with its verdict, what was found, the evidence, when it was measured and the next
  step. An action as next step is named as in the app ("Run Sync clock"). The device's analysis
  marks the user's areas as not collected; the user's own rows take their place.
- **Issues:** each failed or waiting Win32, MSI or MSIX app, remediation, Enrollment Status Page
  item, configuration setting, check-in or sync, with its state, the setting path, product code,
  package family name or exit code where there is one, when it was first and last seen, and the
  next step. At most 200 are listed; the rest are counted.
- **Device:** the product version, when the analysis was made, the device ID, tenant ID, Windows
  build, enrollment ID and time zone, and what could not be collected.

Times are the device's local time with their offset. The same content, shorter, is the DIAGNOSIS
part at the end of `HealthReport.txt`: the areas that are not OK first, then the issues and what
was not collected. The JSON files stay the source; the page and the section are views of them.
When the device's diagnosis is missing from the package, cannot be read or is of a schema the app
does not know, the page and the section say so and show the user's areas only. When the app cannot
make the page or the section at all, the package is saved without it and the app names it among
what was not added.

### The workbook

| Tab | Holds |
|---|---|
| Apps | Each Win32 app: verdict, state, installed, the IME status, assignment, scope, error code and text, version, last update, app ID |
| Remediations | Each remediation: verdict, state, context, last run, exit codes, whether there was error output (yes or empty, never the output), status in words |
| IME log summary | Per app the newest attempt's phase, exit code, downloaded bytes and the estimated next retry; the last check-in, a failed one after it and the last IME start; per IME log and component the errors and warnings of the last 7 days. No log text, command lines or scripts |
| Configuration profiles | Errors and warnings of the MDM admin log, last 7 days: time, level, event ID, CSP path, result code; a row on the Microsoft 365 Apps installation is noted as judged with the work apps |
| Enrollment Status Page | The tracking state per app and policy, the expected items and whether the device or user page is skipped; for Windows Autopilot device preparation the value names of its settings key, without their data, and a failed setup with its error code and day when known |
| MSI apps | MSI line-of-business apps: status, error code, version, scope, product code, download host |
| MSIX apps | MSIX line-of-business apps: package family, status, error code, installed version, scope |

Times in the workbook are Excel dates in the device's time; times in the CSV files are ISO 8601
UTC (`2026-11-14T09:42:00Z`).

### The log rules and the 25 MB limit

- Per IME log, the current file and its newest older copy. For AppWorkload,
  IntuneManagementExtension and AgentExecutor every older copy of the last 24 hours.
- PSADT logs written in the last 30 days.
- At most 8 MB per file: its newest part, starting at a whole line.
- No Sensor or Win32AppInventory log. Each log once.
- The service keeps its zip at 25 MB or less. Over the limit it leaves out, in this order: older
  copies of logs that are not app install logs, then the largest current logs that are not core,
  then older copies of AppWorkload, IntuneManagementExtension and AgentExecutor. The core logs
  (AppWorkload, IntuneManagementExtension, AgentExecutor, AppActionProcessor, HealthScripts,
  ClientHealth), the MDM diagnostics, the tables and the Toolbelt's logs are never left out.
- When the core logs alone are larger, the index says "Still over the limit" and the package is
  delivered anyway. The files the app adds come on top, so the zip in Downloads can be a little
  larger than 25 MB.
- When the logs hold runs of more than one Toolbelt version, the index names the versions.

## Run logs and the history

| What | Where | Holds |
|---|---|---|
| Run log for support | `Downloads\EndpointToolbelt_<Action>_<run ID>.log` | Saved after a service run that failed, ended with warnings (not when the only point is a queued sync), left a problem, ran out of time or was interrupted. A header (app version, device, user, time zone, action, run ID, result, exit code, start, and "Ended" only when confirmed, else "Captured at"), the result cards and the timeline |
| Recent runs | `%LOCALAPPDATA%\EndpointToolbelt\runs\` | Every run and check, newest 50, at most 20 MB together; "Open log as text file" in the app opens them |
| History | `%LOCALAPPDATA%\EndpointToolbelt\history.log` | One line per action: time, user name, action, result with its run ID |
| Engine and service logs | `%ProgramData%\Microsoft\IntuneManagementExtension\Logs\EndpointToolbelt.log` and `EndpointToolbeltService.log` | CMTrace format, 4 MB each with one rolled-over `.lo_` copy; SYSTEM and Administrators only. Intune's Collect diagnostics collects them. Several runs can write at the same time: every line starts with its run ID in brackets, a run starts with "engine started" and ends with "Run ended", followed by its `EndpointToolbelt:SUMMARY` line |
| Event log | Applications and Services Logs, `Endpoint Toolbelt` | One event per run start and end, and every refusal |

The engine and service logs name the user who started a run (by SID) and the apps and results
of their runs; that is why only administrators can read them. Find a run there by its reference.
Check Microsoft connections logs hosts, status codes and outcomes, never a URL, header, cookie or
body. Bring my window back logs the app, never a window title. The safe-mode tools log the app,
never a path or a document. Get a new IP address never logs an address or a network name.

### Codes

| Engine exit code | Meaning |
|---|---|
| 0 | Success; or an information result: the tool's own code was 2 but every finding is OK or information, such as a queued or throttled sync. The engine summary then has `"info": true`, the run log and the history say "completed (INFO)". |
| 1 | Failed |
| 2 | Completed with warnings, including an unverified sync |
| 87 | Unknown action; nothing ran |
| 69001 | Cooldown active; nothing changed |
| 69002 | Blocked by a pending restart |
| 69003 | Nothing to do; the device is current |

| Service result | Meaning |
|---|---|
| Busy (20) | A conflicting action runs on the device (named), the user's own earlier run of the same action still runs, the user already has three runs, or three reads already run |
| ConfirmationRequired (21) | The confirmation was missing, or more users signed in since it was given |
| RateLimited (22) | An hourly limit was reached |
| MultiSessionBlocked (23) | Other users are signed in and the organization blocks it, or they cannot be counted |
| ToolSwitchedOff (24) | The organization switched the tool off |
| EngineNotSigned (30) | App Control, AppLocker, an attack surface reduction rule or security software blocked the engine; see [asr.md](asr.md) |
| EngineTimeout (31), EngineCrashed (32), Interrupted (34) | The run ended without its own result; the records up to then are kept |

The event IDs (1000 to 1020) are listed in [architecture.md](architecture.md#event-ids). The ones
you will meet most: 1000 started, 1001 ended (Warning for exit 2, 69001, 69002), 1002 failed or
interrupted, 1011 rate limit, 1012 multi-session block, 1013 engine blocked by a device policy,
1018 a switched-off tool.

## Remote sessions and multi-session hosts

On Azure Virtual Desktop multi-session hosts, and on any device where other users are signed in:

- **Actions that affect every session** (Full IME reset, Repair Windows Update, Free up disk space,
  Get a new IP address) name the number of other signed-in users in their confirmation. When that
  number grows before the run starts, the user confirms again. When the sessions cannot be
  counted, they are refused.
- **`AllowMachineWideOnMultiSession` = 0** blocks those four while other users are signed in
  (MultiSessionBlocked). A user alone on the host can still run them.
- **Retry work apps and settings** skips the IME restart and the timer clear and only asks for a
  sync.
- **Repair Windows Update** never clears the download cache on a shared device.
- **The support package** is limited to 4 per user per hour.
- **Windows Hello** is Info, and Windows Hello settings that cannot apply count as Info in Work
  settings. A clock the host keeps is Info: "Synced by the virtual machine host".
- **The app diagnosis** shows only the device's and the user's own apps. An app another user also
  has gets no log evidence, because a log line does not always say whose attempt it is.
- **Old records of available apps** are common: Company Portal renews them.
- **The device clock** may be in another zone (often UTC) than the user's; the device report names
  it.
- **The window** follows a resized remote desktop, and the mascot stands still when Windows'
  animations are off.

Intune does not support everything on Windows Enterprise multi-session (for example user-context
apps, the Enrollment Status Page and Autopilot). A failure there may be a limit of the platform,
not of the device.

## What the Toolbelt cannot fix

Escalate these; the Toolbelt can only show them.

| Problem | Why | Where to go |
|---|---|---|
| A broken Intune enrollment (no enrollment, more than one, an expired certificate) | Microsoft documents no local repair | Re-enroll the device; check its record in Intune |
| A package that installs but is not detected (0x87D1041C) | The detection rule or the package is wrong; a retry repeats it | The packaging team |
| An installer exit code (1603, a PSAppDeployToolkit code, a vendor code) | The installer's own failure | The installer's log; the packaging team |
| An Intune code Microsoft does not document | No documented meaning, so no safe step | The IME logs in the support package (AppWorkload, IntuneManagementExtension) |
| A blocked sign-in (Conditional Access) | The device cannot see why | The tenant's sign-in logs |
| A compliance verdict | The device cannot see it | Company Portal's Check status; the device in Intune |
| A policy that blocks Windows Update, a deferral or pause | It is the organization's setting; Intune writes it back | The update ring or Group Policy; an expedited update |
| A recovery key limit in Entra ID | A retry does not help | Remove old keys; find what creates new ones |
| Real-time protection off, another antivirus in charge | A setting, not a repair | Defender policy |
| An Office repair, the new Outlook's cache | Not part of the Toolbelt | Office repair from Settings, or your Office team |
| A device that needs a restart | The app never restarts the device | The user restarts when the organization allows it |
| A failed setting in Work settings | The profile's value or its applicability | The profile in Intune, by the CSP path in the workbook |
| A tool the organization switched off | Organization policy | The trusted service caller, if your organization has one ([trusted-service-caller.md](trusted-service-caller.md)) |

## Troubleshooting: where to look

| Symptom | Look in |
|---|---|
| An app does not install | The Apps tab (verdict, error code), then IME log summary (phase, exit code), then `IMELogs/AppWorkload*.log` |
| An app installs but shows as failed | Apps tab: 0x87D1041C; the detection-script run on the app card; the detection rule in Intune |
| A download that never ends | IME log summary: downloaded bytes and last seen; "stuck" in the run log. Clear downloaded app content, then Retry |
| Apps never arrive | The Intune connection and App installer rows; IME log summary check-in rows (a 401, 403 or proxy error); `IMELogs/IntuneManagementExtension*.log` |
| A setting does not apply | Configuration profiles tab: CSP path and result code |
| Autopilot or the Enrollment Status Page stalls | Enrollment Status Page tab; `MDMDiagnostics.zip` |
| A remediation fails | Remediations tab: exit codes and status; `IMELogs/HealthScripts*.log` |
| An MSI or MSIX line-of-business app fails | MSI apps or MSIX apps tab: status and error code; `MDMDiagnostics.zip` |
| Sign-in prompts keep coming | `dsregcmd_status_user.txt` (PRT, join type) next to `dsregcmd_status.txt`; the Work account row |
| No network or certificate errors | The Network row; the run log of Check Microsoft connections (an inspecting proxy names its certificate authority, a captive portal its host) |
| Windows does not update | The run log of Check Windows Update (verdict, codes, policies); then Repair Windows Update's run log |
| The clock is off | The Clock row and the device report's Time sync line |
| A Toolbelt action did not start | The result code above; the event log (1010 to 1013, 1018); `EndpointToolbelt/EndpointToolbeltService.log` |
| The app cannot reach the service | The service `EndpointToolbeltService` state; event 1013 or 1020; [asr.md](asr.md) for blocked unsigned builds |
| A log is missing from the package | `PackageIndex.txt`, "Left out" |
| Results look older than the user says | The device report's time zone lines; the device clock zone |
