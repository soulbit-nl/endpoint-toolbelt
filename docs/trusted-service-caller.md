# The trusted service caller contract

This page is the contract between Endpoint Toolbelt and the one Windows service an
administrator names in policy as the trusted service caller: today Toolbelt Connect's agent.
Everything a caller may rely on is here; what is not here is not promised. The design decision
and the service-side checks are in [architecture.md](architecture.md#trusted-service-caller)
and [security.md](security.md#trusted-service-caller).

## Protocol version

| Item | Value |
|---|---|
| Protocol version | **1** (`ProtocolInfo.Version`) |
| First Endpoint Toolbelt release with the caller pipe | 1.0.0 |
| Where the version travels | `Request.ProtocolVersion` (sent by the caller), `StatusInfo.ProtocolVersion` (returned by the service) |

The service refuses a request whose `ProtocolVersion` differs from its own with `Rejected` /
`ProtocolMismatch` (11), and its `Message` names the service's version. A caller therefore
checks `StatusInfo.ProtocolVersion` and `StatusInfo.ServiceVersion` from a `GetStatus` first and
stops, with a clear message, when the version is not one it knows.

**Versioning rule.** The protocol version goes up by one on every breaking change: a field or
enum value removed or renamed, a field's meaning or type changed, a message's order or framing
changed, a request type or action a caller had taken away, a limit made smaller. Adding a field
(with a `DataMember` order after the existing ones), a response type, a result code, an action
or an event is not breaking: a caller ignores fields, types and codes it does not know, and the
JSON serializer leaves unknown members alone. The CHANGELOG names every change of the protocol
version, and Toolbelt Connect's `MinToolbeltVersion` names the first Endpoint Toolbelt version
it needs.

## Turning the pipe on

- The policy value `HKLM\SOFTWARE\Policies\EndpointToolbelt\TrustedServiceCaller` (REG_SZ)
  names one service: letters, digits and `_.-`, at most 80 characters, not the product's own
  service. A value under the product's configuration key is ignored.
- The service reads the policy at start and every minute. Only while the value names an
  installed service does `\\.\pipe\EndpointToolbelt.Caller` exist; when the value is removed
  or changed, the pipe closes within a minute. Without the value nothing changes.
- The pipe's DACL grants SYSTEM full control and the named service's SID (`NT SERVICE\<name>`)
  read and write data only; NETWORK is denied; `PIPE_REJECT_REMOTE_CLIENTS` is set.
- After the first request is read, the client process must be the named service's own running
  process, in session 0, with its program file in a folder that only SYSTEM, Administrators or
  TrustedInstaller can change. Otherwise the connection is closed without an answer and event
  1017 is written (at most 10 per 10 minutes). Event 1016 reports the pipe opening and closing.

## Framing and limits

| Item | Value |
|---|---|
| Transport | one named pipe connection per request; byte mode, duplex |
| Message | UTF-8 JSON (`DataContractJsonSerializer`, `DataMember` order), preceded by a 4-byte little-endian length |
| Largest request | 64 KB (`ProtocolInfo.MaxRequestBytes`); a larger length is refused before any buffer is allocated |
| Largest response message | 1 MB (`ProtocolInfo.MaxResponseBytes`); the service keeps every message below it by splitting records and files |
| File chunk | 32 KB of raw bytes per `FileChunk`, base64 in the message |
| Time to send the request | 5 seconds after connecting; a silent client is dropped |
| Open connections | at most 128 in all, at most 7 per account (one per run it may have at once, the Watch connection and three short requests beside them; the caller service's SID counts as one account) |
| Invalid UTF-8, invalid JSON, a length of 0 or above the limit | `Rejected` / `InvalidRequest` (13), or the connection closes |

Strings are plain text without control or format characters. Times are ISO 8601 UTC
instants (`"o"` format); the caller renders local time.

## Requests a caller may send

| `Request.Type` | Value | What it does | Limit |
|---|---|---|---|
| `GetStatus` | 1 | one `Status` response with `StatusInfo` | 60 per minute per caller |
| `RunAction` | 2 | starts one action; the run's messages follow on the same connection | the action's rules below |
| `StartDiagnosis` | 6 | `Accepted` with the analysis ID, then `Diagnosis` | shared with status; a new worker step also uses the read-only run limit |
| `GetDiagnosis` | 7 | the scoped analysis summary or running header | shared with status |
| `GetEvidence` | 8 | a page of typed evidence from the same analysis | shared with status |
| `GetLastResult` | 3 | the caller's own run named by `RunId` (order 42), or without one the run that started last: `LastResult`, then its `Record` messages, then the stored package if any; `NoResult` for a run ID that is not one of the caller's, or for a run whose package was replaced by a newer run's | 60 per minute per caller (20 for each run a caller may have at once) |
| `CancelRun` | 9 | asks to stop the caller's own run named by `RunId` (order 42), or without one its run of `Action`, when it is a read (`DiagnoseApps`, `CheckWindowsUpdate`, `CheckDefenderBlocks`, `CollectDiag`): `Ack`, then the run's own end says how it ended (`Interrupted`, or its normal result when the engine finished first); `NotFound` (42) when the caller has no such run (a run ID of another caller is never found) or its result is already in, `InvalidRequest` for an action that changes the device or a run ID that is not one | 20 per minute per caller, its own budget |

Everything else is refused with `Rejected` / `InvalidRequest` (13) and the message "This
request is not available to the trusted service caller": `ReportClientEvent` (4), `Watch` (5)
and any unknown type.

`Request` fields: `ProtocolVersion`, `Type`, `Action` (for `RunAction`), `Confirmed`,
`ConfirmedOtherSessions` (the number of other sessions the status reported when the caller
asked its user to confirm; -1 when it did not), `ConfirmationNonce` (below), `InterfaceIndex`
(order 9: for `RenewIpAddress` only, the interface index of the network adapter to renew;
0 for every other action), and `ClientEventId` / `ClientEventText`, which the caller never uses.

## The confirmation nonce

Every `Status` answer carries `StatusInfo.ConfirmationNonce`, a nonce for this caller. A
`RunAction` that needs a confirmation (`Confirmed`) or the other-sessions acknowledgement
(`ConfirmedOtherSessions`) must send one of the caller's nonces back in
`Request.ConfirmationNonce`; the run spends it. A nonce is valid for 15 minutes, for the
account it was issued to, once; the service keeps the newest 8 per caller. Without a valid
nonce the answer is `Rejected` / `ConfirmationRequired` (21) with a message that names the
status. So the caller's flow is: `GetStatus`, show the warning (and the other-sessions count)
to its user, `RunAction` with `Confirmed`, `ConfirmedOtherSessions` and the nonce. Actions
without a warning (and a machine-wide action while nobody else is signed in) need no nonce.
The fields are additive (orders 8 and 26): the protocol version stays 1, and an older service
ignores the request field.

## Actions and gates

The caller gets the same action enum and the same rules as a signed-in user: not more, not
less, with one exception: a tool the organization switched off with the policy value
`DisabledTools` is refused to a user (`ToolSwitchedOff`, 24) but not to the caller, so the
service desk keeps it. The service enforces every other gate; the caller cannot skip one.

| Action | Value | Confirmation (`Confirmed`) | Machine-wide gate | Counts toward the rate limit | Produces a file |
|---|---|---|---|---|---|
| `RetryAppsAndPolicies` | 1 | no | no | yes | no |
| `ClearAppCache` | 2 | yes | no | yes | no |
| `FullReset` | 3 | yes | yes | yes | no |
| `RepairWU` | 4 | yes | yes | yes | no |
| `CollectDiag` | 5 | no | no | no (package limit instead) | yes |
| `BackupRecoveryKey` | 6 | no | no | yes | no |
| `SyncClock` | 7 | no | no | yes | no |
| `UpdateDefender` | 8 | no | no | yes | no |
| `FreeDiskSpace` | 9 | yes | yes | yes | no |
| `DiagnoseApps` | 10 | no | no | no (read-only limit instead) | no |
| `RenewIpAddress` | 11 | yes | yes | yes | no |
| `CheckWindowsUpdate` | 12 | no | no | no (read-only limit instead) | no |
| `CheckDefenderBlocks` | 13 | no | no | no (read-only limit instead) | no |
| `MeasureDiskSpace` | 14 | no | no | no (a limit of its own: 100 requests, 4,000 named folders and 15 minutes of engine time per hour per caller) | no |

`MeasureDiskSpace` (Analyze disk space) is not offered to this caller: its result follows the
rights of the signed-in user who asks, so the service answers it only to that user's own app and
refuses it here with `InvalidRequest` (13).

`DiagnoseApps` is read-only; see
[The read-only app diagnosis](#the-read-only-app-diagnosis) below. `RenewIpAddress`
renews the DHCP lease of one physical network adapter, the one `InterfaceIndex` names; see
[Get a new IP address](#get-a-new-ip-address) below. `CheckWindowsUpdate` is read-only;
see [Check Windows Update](#check-windows-update) below. `CheckDefenderBlocks` is read-only;
see [Check Defender blocks](#check-defender-blocks) below.

Gates, in the order the service applies them, each answered with `Rejected` and a result code:

1. `ProtocolMismatch` (11): the protocol version differs.
2. `InvalidRequest` (13): an action outside the table, or `RenewIpAddress` without a
   positive `InterfaceIndex`, or another action with one.
   (here a user gets `ToolSwitchedOff` (24) for a tool the organization switched off; the
   caller never does, so a caller that does not know code 24 never sees it.)
3. `Busy` (20): the request may not start now: an action it may not run beside is running
   (`Response.BusyWith`, order 40, names it; see below; also one of the caller's own runs), the
   caller's own earlier run of the same action still goes on (`BusyWith` names it), the caller
   already has three runs (`ActionConflicts.RunsPerCaller`, the device diagnosis included), or
   three reads already run on the device. Checked before any rate
   limit, so a refused request costs nothing. `StatusInfo.RunningActions` lists what runs.

   What may run at once: one action that changes the device (`RetryAppsAndPolicies`,
   `ClearAppCache`, `FullReset`, `RepairWU`, `BackupRecoveryKey`, `SyncClock`, `UpdateDefender`,
   `FreeDiskSpace`, `RenewIpAddress`) at a time; up to three reads (`DiagnoseApps`,
   `CheckWindowsUpdate`, `CheckDefenderBlocks`, `MeasureDiskSpace`, `CollectDiag` and the device
   diagnosis) beside it and beside each other; but `DiagnoseApps` and the device diagnosis not
   beside `RetryAppsAndPolicies`, `ClearAppCache` or `FullReset`, `CheckWindowsUpdate` not beside
   `RepairWU`, `CheckDefenderBlocks` not beside `UpdateDefender`, `MeasureDiskSpace` not beside
   `FreeDiskSpace`, `CollectDiag` not beside any change, and no read beside `SyncClock` or
   `RenewIpAddress`. The later request gets `Busy`; a running run is never stopped for it.
4. `ConfirmationRequired` (21): the action needs `Confirmed` and it is false.
5. `MultiSessionBlocked` (23): a machine-wide action while the other sessions cannot be counted,
   or while other users are signed in and the device's configuration
   `AllowMachineWideOnMultiSession` is off.
6. `ConfirmationRequired` (21): a machine-wide action with other users signed in and
   `ConfirmedOtherSessions` lower than the number of other sessions right now (the caller
   showed an older count, or none).
7. `ConfirmationRequired` (21): the action needed a warning (a confirmation, or other users
   signed in) and `ConfirmationNonce` is not a valid nonce of this caller.
8. `RateLimited` (22): more than `UserRateLimitPerHour` (default 20, 1-60) counted actions in
   the last hour for this caller, or more than 4 support packages per hour on a shared device,
   or more than 30 read-only runs per hour for this caller (`DiagnoseApps`,
   `CheckWindowsUpdate` and `CheckDefenderBlocks`, together).
9. The engine's cooldowns are checked by the engine after its read-only diagnosis: a run that
   is accepted can still end with exit code 69001 (`CooldownActive`) and the next time in
   `StatusInfo.Cooldowns`. 69002 is a pending restart, 69003 nothing to repair.

For the caller, "other sessions" are counted relative to the console user when that user is
the only one signed in, otherwise every user session is an other session. The caller's rate
limits and stored results are kept under the caller service's SID, apart from every local
user's; the engine's cooldowns are per device and shared by everyone.

## The read-only app diagnosis

`DiagnoseApps` (value 10) reads what the IME last recorded per Win32 app and changes nothing:
no sync, no reset, no retry-timer clear, no IME restart, no support package, no cooldown, no
restart marker. It is a `RunAction` like the others (a read: `Busy` while a change it may not
run beside runs, see the gates above; stored as the caller's last result), with a time limit of 5 minutes, no confirmation and no
machine-wide gate. It does not count toward `UserRateLimitPerHour`; its own limit is 30 per
hour per caller (`RateLimited`, 22).

**Whose apps.** The device scope, and the scope of the user the run is for (the console user
when that user is the only one signed in, see [What the caller never gets](#what-the-caller-never-gets));
apps of other users are only counted (`otherscopes`). A user whose account has no Entra object
ID (a local or Active Directory account) gets the device scope only (`userscope` false).

**Records**, besides the usual `progress`, `finding` and `summary` (the summary has
`changes` 0):

- `app-diagnosis`, one per app record, at most 150, sorted by verdict (the ones another attempt
  does not fix first): `diagnosis` (the run ID, which identifies this diagnosis), `app` (the
  app ID), `name` (from the IME's own policy lines; empty when not found), `scope` (`device` or
  `user`, never the user's ID), `intent` (`required`, `available`, `uninstall`, `dependency`,
  or empty), `revision` (number, -1 when unknown), `verdict` (`PACKAGING`, `RESTART-FIRST`,
  `NOT-APPLICABLE`, `DEPENDENCY`, `RETRY-HELPS`, `UNKNOWN`, `OK`, `IN-PROGRESS`, `PENDING`,
  `NO-STATE`, `AVAILABLE`, `NO-ACTION`), `state` (the recorded state in words), `enforcement`
  (the IME's enforcement state number, or null), `code` (the error code as `0x` and eight hex
  digits, or empty), `installed` (`yes`, `no` or empty), `observed` (when the IME last updated
  the record, ISO 8601 UTC; empty when unknown), `phase` and `attempt` (how far the newest
  attempt in the IME log got, as a phase name and in words; empty without log evidence),
  `attemptutc` (the newest log line of that attempt, UTC), `attemptstart` (its first line, UTC),
  `nextretry` (the IME's own next attempt, estimated as 24 hours after the failure it recorded, UTC; empty when unknown),
  `download` (true when the failure is a download or network problem), `shared` (true when
  another user on the device has the same app, so no log evidence is given). It adds `kind`:
  `win32`, `store` (a Microsoft Store app the IME installs through WinGet, known by a WinGet code
  `0x8A15xxxx` or the IME log's WinGet lines), `msi`, `msix` or `office`; a caller that ignores it
  reads the record as before. For `store` and `msi`, `codemeaning` (the code in words from the shared table),
  `codestep`, `codesupport` and, for `store`, `codenext` (`connectivity`, `retry`, `it`,
  `restart`, `wait` or `none`). For a `PACKAGING` app it adds `rules` (each detection rule
  checked on the device in one sentence, one per line, at most 10, each at most 300 characters),
  `rulesresult` (each rule's result in the same order: `pass`, `fail` or `notChecked`, comma-separated),
  `rulesutc` (when the IME logged the rule list, UTC), `rulestotal` (the app's number of rules),
  `rulesproblem` (why no rule was checked; empty when they were) and `quickstop` (the seconds from
  the install's start to its success when that was at most 5 and nothing any rule looks for
  exists, not even the key or folder of a registry or file rule; null otherwise). These go to the caller of this action only, never into the device
  diagnosis.
- `app-diagnosis` with `kind` `msi`, one per MSI line-of-business app the MDM stack recorded
  (EnterpriseDesktopAppManagement) for the device or the caller (other users only counted), after
  the IME's apps: `app` (the MSI product code, lower case, without braces; not an Intune app ID),
  `name` (from Windows Installer's uninstall key when installed, else empty), `namesource`
  (`installer` with a name, else empty), `scope`, `intent` empty, `revision` null,
  `verdict` (from the CSP's `Status`: 70 `OK`; 10, 20, 40, 50 and the retries 25 and 55
  `IN-PROGRESS`; 48 `PENDING`; 30 and 60 `RETRY-HELPS`; 60 with 3010 or 1641
  `RESTART-FIRST`; another value `UNKNOWN`; none `NO-STATE`), `state` (the status in words with
  the code's name), `code` (`LastError`), `observed` (when the app's key was last written),
  `download` (statuses 25 and 30), `msistatus`, `version`, `downloadhost` (the host of the
  download address only, never its path or query), `retryindex` and `retrycount`.
- `app-diagnosis` with `kind` `msix`, one per MSIX or Appx line-of-business app install the
  MDM stack holds (EnterpriseModernAppManagement AppInstallation, through the MDM WMI Bridge) for
  the device or the caller (other users are not read), after the MSI apps: `app` (the package
  family name), `name` and `namesource` empty, `scope`, `intent` empty, `revision` null,
  `verdict` (from the CSP's `Status`: 0 and 1 `IN-PROGRESS`, 2 `RETRY-HELPS`, 3 `OK`, another
  value `UNKNOWN`, none `NO-STATE`), `state` (the status in words with the code's name), `code`
  (`LastError`), `observed` (when it was read: the CSP gives the state as it is now), `download`
  (0x80073CF5), `codemeaning`, `codestep`, `codesupport` and `codenext` (`it`, `wait`,
  `connectivity` or `none`) from the AppX code table, `msistatus` null, `version` (the version
  installed now, empty when none), `downloadhost` empty, `retryindex` and `retrycount` null.
- `app-diagnosis` with `kind` `office`, once for the device when the Office CSP recorded a
  Microsoft 365 Apps installation (`HKLM\SOFTWARE\Microsoft\OfficeCSP\<id>`, at most 10 read),
  after the MSIX apps. One record decides it: an installation that succeeded and whose products
  Click-to-Run has, when no other record failed except installations whose products Click-to-Run
  has too; else a running record written in the last 24 hours (or at an unknown time); else a failed
  installation, a failed removal, a failed record, an older running record, one that succeeded, the
  newest. Its fields: `app` (that installation's id), `name` `Microsoft 365 Apps`, `namesource` empty, `scope`
  `device`, `intent` (`uninstall` for a configuration that only removes Office, else empty),
  `revision` null, `verdict` (Status 0 or FinalStatus 70 `OK`; 997 without FinalStatus
  `IN-PROGRESS`; another status or FinalStatus 60 `RETRY-HELPS`; no status `NO-STATE`; anything
  else `UNKNOWN`; and `UNKNOWN` with `repeats` true when the installation succeeded, or runs again
  with Office already installed, and has at least 3 failed MDM commands in 7 days, the newest in
  the last 24 hours and the first at least 12 hours before it), `state` (in
  words), `code` (the failure status: decimal, or `0x` and eight hex digits for an HRESULT),
  `installed` (`true` when Click-to-Run has every product the configuration adds), `observed`
  (when the record was last written), `download` (status 1460), `codemeaning`, `codestep`,
  `codesupport` and `codenext` (`it`, `wait`, `connectivity` or `restart`) from Microsoft's status
  table, `version` (Click-to-Run's version when it has the products), `failures` (failed MDM
  commands on the installation in the last 7 days, from writers outside a user session),
  `failfirst` and `faillast` (UTC) and `repeats`; an Add or "Replace or Add" answered `0x82AA0002`
  (the node already exists) is not a failure and is counted in `exists` instead; `others` (the other
  installation records), `otherstate` (each as "installation <id>: <state>", joined with "; "),
  `otherfailed` (the newest other record that failed, its status in words; empty when none),
  `otherremoval` (that one is a removal), `otherrunning` (another record runs), and
  `officeinstalled` with `officeversion` (Office is installed through another record than the one
  that decides, with Click-to-Run's version). The
  configuration XML is never written.
- `apps-diagnosis`, once, after the list: `diagnosis`, `present` (the IME has app state on this
  device), `records` (app records read), `listed` (records sent), `scopes`, `otherscopes`,
  `userscope`, `logevidence` (the IME log could be read); `msi` (MSI app records sent) and
  `msiotherscopes` (other users with MSI apps, counted only); `msix` (MSIX app install
  records sent); `office` (Microsoft 365 Apps records sent: 1 when the device has an installation record).

Exit code 0 when the state was read (also when there is none), 1 when it could not be read
(finding `DIAG-APPS-UNREADABLE`). A service that does not know an action answers with
`Rejected` / `InvalidRequest` (13), the gate for an action outside its table, before anything
runs. New actions and new record types are additions: the protocol version stays 1.

## Get a new IP address

`RenewIpAddress` (value 11) renews the DHCP lease of one network adapter: the physical adapter
whose interface index the request names in `InterfaceIndex` (a positive number; the service
refuses the action without one, and refuses an index on any other action). The engine reads the
adapters itself and renews nothing when no physical adapter has that index. It asks Windows to
renew that adapter's lease (`Win32_NetworkAdapterConfiguration.RenewDHCPLease`, no `cmd.exe`,
no `ipconfig`), then reads the adapter again for up to 15 seconds. It needs a confirmation and
it is machine-wide (the connection on that adapter drops for a moment for everyone on the
device), with a time limit of 5 minutes, and it counts toward the rate limit.

**Records**, besides the usual `progress`, `finding`, `change` and `summary`: one
`ip-renew` with `result` (`got-usable-address`, `no-answer`, `renew-failed`,
`fixed-address`, `disabled`, `no-driver`, `no-media` or `not-found`), `kind`
(`ethernet`, `wi-fi`, `other` or `unknown`), `lease` (`yes` when the adapter has a usable
IPv4 address afterwards) and `renew` (`done`, `timeout`, `failed`, or empty when nothing was
renewed). No record carries the adapter's name, an address or a Wi-Fi network name. Exit code 0
for a usable address, 1 for none (or the adapter not found), 2 when the adapter is turned off,
has no driver or no cable or Wi-Fi connection, 69003 for a fixed address (nothing to renew). A
service that does not know the action answers `Rejected` / `InvalidRequest` (13), as above.

## Check Windows Update

`CheckWindowsUpdate` (value 12) reads why Windows does not update and changes nothing: the last
successful quality update and how long ago, the update failures logged since then (with the
shared code table's plain words), what Group Policy, the Update CSP and Settings say about the
update source and timing (an update server, "Do not connect to any Windows Update Internet
locations", access switched off, automatic updates off, a pause, a deferral), the start types of
the services Windows Update needs, a pending restart and the free space on the system drive. It
searches for no update and starts no worker. No confirmation, not machine-wide, a time limit of
5 minutes, and it shares the read-only limit of `DiagnoseApps` (30 per caller per hour).

**Records**, besides the usual `progress`, `finding` and `summary`: one `wu-check` with
`verdict` (`up-to-date`, `behind`, `failing`, `no-history`, `blocked-by-policy`,
`services-disabled`, `restart-pending` or `low-space`), `lastmonth` (the patch month of the last
successful quality update, `yyyy-MM`, or empty), `days` (days since then, or null), `behind`
(months behind, or null), `codes` (up to four failure codes, `0x` plus eight hex digits,
separated by spaces), `failed` (failed quality update installs in the history since then),
`policy` (comma-separated tokens: `wsus`, `no-internet`, `access-off`, `auto-off`,
`paused-policy`, `paused-user`, `deferred-<days>`, or `none`), `disabled` (update services that
are disabled or missing), `restart`, `freegb` (whole GB, or null), `lowspace` and `repair`
(true when Repair Windows Update can help: the device is behind and no policy, disabled service
or pending restart stands in the way). Each finding carries one next step. No record names the
update server, a path, a user or the device. Exit code 0 when the device is up to date and no
finding needs checking, and also when every finding is information although the device is not up
to date (a policy decides, a deferral, WSUS); 2 otherwise. Exit 0 therefore does not mean
"up to date": read the record's `verdict` (also in the history line), not the exit code. A service that does not know the action answers `Rejected` /
`InvalidRequest` (13).

## Check Defender blocks

`CheckDefenderBlocks` (value 13) reads what Microsoft Defender logged in the last 14 days and
changes nothing: threat detections (event 1116, with what Defender did from its action events 1117, 1118 and 1119), attack surface reduction rules that blocked
(1121) or only audited (1122), controlled folder access (1123 block, 1124 audit; 1127 and 1128 for
a disk's sectors) and network protection (1126 block, 1125 audit), from the Microsoft Defender
operational log, which a standard user cannot read. No confirmation, not machine-wide, a time limit of 5 minutes, and it shares the
read-only limit of `DiagnoseApps` (30 per caller per hour).

**What the caller gets.** Events are grouped per protection and per thing that was stopped (the
program an attack surface reduction rule kept from starting, or the process for a rule that stops
what a process does; the app controlled folder access kept out; the process and destination of a
network protection event), with a count and the newest time; at most ten groups are named, the
rest counted. The result covers the device and the
caller: an event whose user is Windows or a service account, or the caller's own account, is
shown; an event of any other account (also one Windows cannot resolve) and an event without a user
are counted only. A path below the caller's profile starts with `%USERPROFILE%`; a path below any
other profile of the device (in any of its forms) is replaced by a fixed text; a device or volume
path outside the profiles is written as its file name; only the event values the check uses are
read, so the command lines an event carries are never read; a destination is reduced to its host
name; no account name is returned. SmartScreen in Microsoft Edge and the firewall are not read.

**Records**, besides the usual `progress`, `finding` and `summary`: one `defender-check` with
`verdict` (`none`, `audits`, `blocks` and `detections` (of the last 72 hours), `earlier` (blocks or
detections in the period, none of the last 72 hours), `empty` (the log holds no events),
`not-active` (Microsoft Defender Antivirus is passive or off and nothing was found),
`state-unknown` (nothing was found and Defender's status could not be read) or `unreadable`), `defender` (`active`, `passive`, `off` or `unknown`), `days` (14), `detections`,
`blocks` (attack surface reduction rules), `folderBlocks` (controlled folder access),
`networkBlocks` (network protection), `audits` (of every protection), `others` (events of other
users, not shown), `groups` and `truncated` (the log
held more than the 2000 events the check reads), `recentHours` (72), `recentDetections` and
`recentBlocks` (of those hours, every protection's blocks together) and `newest` (when the newest
block or detection of the period was logged, UTC, `yyyy-MM-ddTHH:mm:ssZ`, empty when there is
none); a service older than these four fields does not write them, and its `blocks` and
`detections` verdicts cover the whole period. With an active Defender (not passive or off, and
a log that holds events) the record also has the health facts: `quickScan` and `fullScan`
(UTC, `yyyy-MM-ddTHH:mm:ssZ`, empty when none is recorded), `rtp` (`on`, `off` or
`unknown`), `offNow` (real-time protection, the antivirus or the antispyware is off now),
`protectionOff` (events 5001, 5012 and 5010), `featureFailures` (3002), `tamperBlocked`
(5013), `updateFailures` (2001, 2003, 2004), `updateWarning` (a failed update no later update
is known to have fixed) and `healthRead` (`full`, `short` when the log reaches less than the
period, or `none`). The health events are read apart from the blocks, at most 500, so they never
use up the blocks' cap; the scan events (1000 to 1005) and the configuration change event (5007)
are never read. The findings are `DEFCHECK-DETECTION-<n>`,
`DEFCHECK-BLOCK-<n>`, `DEFCHECK-AUDIT-<n>` (of the last 72 hours), `DEFCHECK-EARLIER-DETECTION-<n>`,
`DEFCHECK-EARLIER-BLOCK-<n>`, `DEFCHECK-EARLIER-AUDIT-<n>` (earlier in the period, information),
`DEFCHECK-RECENT-NONE` (OK: nothing of the last 72 hours while earlier ones are listed), `DEFCHECK-NONE`, `DEFCHECK-EMPTY`, `DEFCHECK-NOT-ACTIVE`, `DEFCHECK-STATE-UNKNOWN`, `DEFCHECK-MORE`,
`DEFCHECK-OTHER-USERS`, `DEFCHECK-TRUNCATED`, `DEFCHECK-SHORT-LOG` and `DEFCHECK-UNREADABLE`, and for
the health facts `DEFCHECK-SCAN`, `DEFCHECK-NOT-OFF`, `DEFCHECK-OFF-<n>`, `DEFCHECK-OFF-NOW`,
`DEFCHECK-FEATURE`, `DEFCHECK-TAMPER-<n>` and `DEFCHECK-UPDATE-<n>`.

**Exit codes:** 0 when nothing was blocked and no threat was detected in the last 72 hours (audits
only count as nothing blocked; earlier blocks and detections too; a passive Defender too, and an
empty log while Defender is not active), 2 when a protection blocked or a threat was detected in
the last 72 hours, the log holds no events while Defender is active or the
log could not be read, and also when protection is off now, was switched off
without being on again, a real-time protection feature failed or an update failed without a later
one. A service that does not
know the action answers `Rejected` / `InvalidRequest` (13), as above.

## The messages of a run

After `RunAction` the service answers on the same connection, in this order:

1. `Accepted` (2) with `Result = Accepted` (1), `Action` and `RunId`, or `Rejected` (3) with
   one of the codes above and a `Message`.
2. Zero or more `Record` (4): one engine record each, a JSON object as text in `Record`
   (`type` progress, finding, change or result; `run`; `ts`; the fields of its type). The
   records are the only detail a caller shows; it never parses the service's `Message` texts.
3. For a run that produced a file: `FileStart` (5) with `FileName`, `FileLength` and
   `FileSha256`, then `FileChunk` (6) messages with base64 `Data`, then `FileEnd` (7). The
   caller checks the hash.
4. `Completed` (8) with `Result` and `ExitCode`: `Completed` (0) when the engine ran (then the
   exit code says how it ended: 0 success or an information result (the summary record's `info`
   is true when the tool's own code was 2 and every finding is OK or information), 1 failed,
   2 with warnings, 87 invalid action, the 69001-69003 codes above), or `EngineNotSigned` (30), `EngineTimeout` (31), `EngineCrashed`
   (32), `EngineDidNotStart` (33), `Interrupted` (34) when it did not.

A caller that loses the connection during a run asks `GetLastResult` later: the run goes on in
the service, the result is stored under the caller's SID, and `LastResultInfo.InProgress` says
whether it is still running. Each run's result is kept under its run ID (the newest 10 per
caller): send `RunId` with `GetLastResult` for a run of your own, or none for the run that
started last (as an older caller does).

## What the status returns

`StatusInfo`: `ProtocolVersion`, `ServiceVersion`, `RunningAction` and `RunningSinceUtc` (the
action that changes the device while one runs, else the oldest run), `RunningActions` (order 40:
every action running on the device, oldest first, never whose; null from a service that predates
it, which runs one at a time) and `DeviceDiagnosisRunning` (order 41), `OwnRuns` (order 42:
the caller's own runs in progress, oldest first, each with `Action`, `RunId` and `StartedUtc`;
never another caller's; null from an older service, which runs one thing per caller),
`EndedRuns` (order 43: the caller's own runs that ended and started within the last day, still
kept, newest first, in the same form; null from an older service),
`OtherSessions`, `AllowMachineWideOnMultiSession`, `SupportText` and `SupportUrl` (the
device's configured IT support text and link), `Branding` (order 44: the organization's look as the
service resolved it, with each value's source and each image's path and SHA-256; see
[Branding](admin-guide.md#branding)), `Enrolled`, `RestartRequiredSinceUtc` and
`RestartRequiredBy`, `Cooldowns` (action and `AvailableAtUtc`), the caller's own last result
summary (`HasLastResult`, `LastResultAction`, `LastResultRunId`, `LastResultInProgress`,
`LastResultCode`, `LastResultExitCode`), the last MDM sync (`LastSyncUtc`, `LastSyncSource`),
the IME check-in (`LastImeCheckInUtc`, `ImeCheckInErrorUtc`, `ImeCheckInError`,
`ImeCheckInUnavailable`) and the device `Readouts` (compliance settings, Defender, clock,
profile errors, Intune connection: tokens, times and counts only), `ConfirmationNonce`,
and the IME's newest start (`ImeStartUtc`, `ImeFirstCheckInDueUtc`; when the IME said it
would do its first check-in after a start or restart, null from a service that predates it), and
`MdmEnrollmentId` (the EntDMID of the one active Intune enrollment, as a GUID; null without
exactly one enrollment, when it cannot be read, or from a service that predates it), and
`DisabledTools` (order 31: the tools the organization switched off with the policy value of
that name, the service tools by their action names and the app tools by names of their own;
empty when none is off, null from a service that predates it). The caller may still run a
switched-off tool; it can use the list to tell its operator that the user does not see it.

## What the caller never gets

- Another account's data: results, packages and rate limits are per SID; a local user never
  sees the caller's results and the caller never sees a user's.
- A user's data from a run unless that user is at the console and the only one signed in
  (then the engine includes that user's scope, as for a local run); otherwise the device
  scope only.
- Client events (`ReportClientEvent`), the shutdown watch (`Watch`), anything on the user pipe
  `\\.\pipe\EndpointToolbelt`, or any request from a session other than 0 or from a process
  other than the named service's.
- A way around a gate: confirmations (with their nonce), the multi-session rules, the rate
  limits, the rules of what may run at once (up to three runs per caller included) and the cooldowns
  apply to the caller as to a user. `CancelRun` and `GetLastResult` find the caller's own runs only,
  never a user's, also not by a user's run ID. The one gate
  that does not apply to the caller is a tool switched off by `DisabledTools`.
- Free text into the service: a request is an enum, flags and counts; nothing the caller sends
  becomes a path, an argument or a script.
- A stable `Message` text: the plain-language texts in `Rejected` and `Completed` may change
  without a protocol version change; a caller branches on `Result`, `ExitCode` and the
  records' `type` and ids, never on text.