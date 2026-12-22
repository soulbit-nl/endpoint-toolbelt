# The device diagnosis contract

> **Status:** in validation for the next release candidate. Release verification is pending.

The device diagnosis is one read-only analysis of an Intune-managed device. The engine reads the
device's own evidence (the Intune Management Extension logs, the MDM admin event log, the app
state), decides what each observation means, and returns typed facts. The app's For IT support
page and a trusted service caller ([trusted-service-caller.md](trusted-service-caller.md)) read
the same answer; neither one decides on its own what a log line means.

## Versions

Three versions are kept apart:

| Version | Where | Goes up when |
|---|---|---|
| Protocol version | `ProtocolInfo.Version`, `StatusInfo.ProtocolVersion` | the pipe framing or an existing request breaks (the rule in trusted-service-caller.md). Adding the diagnosis requests below is not breaking. |
| Schema version | `schemaVersion` in every diagnosis answer, `StatusInfo.DiagnosisSchemaVersion` | `"major.minor"`. Minor: a field, an enum value or an issue type added. Major: a field removed, renamed or given another meaning. |
| Rules version | `rulesVersion` in every diagnosis answer | the recognition rules change (a pattern, a meaning, an evidence rule). It says which rule set produced the answer; it never changes the shape. |

The current schema is 1.2. Schema 1.1 only adds to 1.0: the header's `device` and `missing`, the
`areas`, four issue types, four optional issue members and the next step `support`. Schema 1.2 only
adds to 1.1: the optional issue members `detectionRules` and `detectionRulesUtc`, in the support
package only. Nothing was renamed or removed, so a reader of an earlier minor version reads a later
answer, and a reader of a later minor version reads an earlier answer with those members empty.

A reader checks `StatusInfo.DiagnosisSchemaVersion` first. An empty value means the service has no
diagnosis; a major version the reader does not know makes only the diagnosis unavailable, never
the rest of the pipe. A reader ignores fields and enum values it does not know.

## Requests

All three are read-only, need no confirmation and run no repair.

| Request | Parameters | Answer |
|---|---|---|
| `StartDiagnosis` | `Depth`: `recent` (the current evidence) or `further` with the `AnalysisId` of an analysis to extend into older evidence; `Reuse` (boolean, for `recent`) | `Accepted` with the `AnalysisId` at once, then, when the step ends, one `Diagnosis` message on the same connection; or `Rejected` (`Busy`, `RateLimited`, `NotSupported`) |
| `GetDiagnosis` | `AnalysisId` | one `Diagnosis` message: the header, the issues and the coverage (no events). While a step of the analysis still runs: the header only, with `status` `running` |
| `GetEvidence` | `AnalysisId`, `SubjectKey` or a list of `EventId`s (at most 100), `Cursor` (empty for the first page) | one `EvidencePage` message: events in source order and the next cursor (empty after the last page) |

A caller that cannot keep the connection open until the step ends asks `GetDiagnosis` until the
status is no longer `running`; that request counts against the same read-only rate limit as
`GetStatus`.

Results of these requests, as `Rejected` with a result code (codes added to the protocol, not a
breaking change):

| Code | When |
|---|---|
| `NotSupported` | the service has no diagnosis, or not this schema's major version |
| `NotFound` | the ID is not an analysis of this caller and scope, or never existed |
| `NoLongerAvailable` | the analysis ended (expired, replaced, a scope change, a service restart), or an evidence reference points to a file or log generation that is gone |
| `Busy`, `RateLimited` | as for the other requests |

Rules:

- An analysis belongs to the caller that started it and to the scope the service granted at that
  moment (below). Another caller, or the same caller with another scope, gets `NotFound` for its
  ID. Every caller of the trusted caller pipe is one caller to the service: a remote reader that
  serves several people binds an analysis to one of them itself.
- With `Reuse`, the service answers with the caller's newest analysis of the same scope when it is
  younger than 5 minutes, and starts no run.
- The service keeps at most two analyses per caller, each for 30 minutes, and none after a
  restart. A third `StartDiagnosis` that starts a run ends the caller's oldest analysis; its ID
  then answers `NoLongerAvailable`. A change of the scope it would grant now (another signed-in
  user, a second user signing in) ends the caller's analyses the same way. A cursor works only
  inside its own analysis.
- Evidence answers come from what the analysis recorded. An event that refers to a file or a log
  generation that has since rotated, been cleared or replaced makes the request answer `NoLongerAvailable`;
  a newer file never answers for an older reference.
- Each step (`recent`, or one `further` step) is one bounded engine run that holds the service's
  single action worker for at most 30 seconds (the target that is measured before release);
  a repair can run between two steps.
- The diagnosis is never part of `GetLastResult` or the per-caller last run.

## Formats of the parameters

Every parameter has a fixed form, so a caller can check it as a typed value before it sends it:

| Parameter | Form | At most |
|---|---|---|
| `AnalysisId` | 32 lowercase hex characters: `^[0-9a-f]{32}$` | 32 |
| `EventId` | opaque: `^[A-Za-z0-9_-]{1,64}$` | 64 |
| `Cursor` | opaque, valid only in its analysis: `^[A-Za-z0-9_-]{1,512}$` | 512 |
| `SubjectKey` | the grammar below | 200 |
| `Depth` | `recent` or `further` | |

`SubjectKey`, schema 1.0 (a later minor version may add forms; a reader that does not know a form
treats the key as opaque):

```
app:<guid>:device | app:<guid>:user
imeCheckIn:device
mdmSync:<guid>
setting:<guid>:<hash>:<operation>

<guid>       36 lowercase characters: ^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$ (the app ID, the enrollment ID)
<hash>       32 lowercase hex characters (the first 16 bytes of SHA-256 over the setting's full path)
<operation>  add | replace | delete | exec | get
```

Schema 1.1 adds these forms, used only in the support package (the issues they name come from the
package's own tables; `GetEvidence` does not take them):

```
msi:<guid>:device | msi:<guid>:user            (the MSI product code)
msix:<family>:device | msix:<family>:user      (the package family name: ^[A-Za-z0-9._-]{1,120}$)
remediation:<guid>                             (the remediation policy ID)
esp:device:<hash> | esp:user:<hash>            (<hash> over the item's category and name, as above)
```

## Size limits

Measured after serialization, as UTF-8 bytes of the whole message:

| Message | At most |
|---|---|
| `Diagnosis` | 256 KiB; issues beyond it are left out, counted and marked in the header (`issuesTruncated`) |
| `EvidencePage` | 128 KiB and 100 events |
| One string field | 2,000 characters |

A byte limit is never more characters than bytes, so every answer also stays under 256 Ki
characters, inside a relay's 512 Ki character pass-through and the 1 MiB pipe frame, with room
for an envelope.

The JSON holds objects, arrays, strings, integers and booleans only: no floating-point numbers, no
duplicate keys, at most 8 levels deep. Times are ISO 8601 UTC instants (`"o"` format).

## The header

| Field | Meaning |
|---|---|
| `schemaVersion`, `rulesVersion` | as above |
| `productVersion` | the Endpoint Toolbelt version that produced it |
| `analysisId` | 32 lowercase hex characters |
| `measuredUtc` | when the engine read the evidence |
| `scope` | `device`, or `deviceAndUser` (the requesting user, or the console user for a trusted caller, as in [trusted-service-caller.md](trusted-service-caller.md)) |
| `otherUsers` | how many other user scopes the evidence held: a count only |
| `status` | `running` (a step still runs; the header only), `complete`, `partial` (coverage says why) or `failed` |
| `issuesTruncated` | how many issues were left out for the size limit |
| `device` | schema 1.1, support package only: `deviceId` (the Microsoft Entra device ID), `tenantId`, `osBuild` (as `10.0.26100.2605`), `enrollmentId` (the Intune MDM enrollment), `timeZone` (the Windows time zone ID). Read by the engine as SYSTEM; a value it cannot read is left out. Never a computer name, a user name or a sign-in name. |
| `missing` | schema 1.1, support package only: the parts of the package that could not be collected, as short phrases (at most 50), as far as known when the analysis was written (below) |

## Issues

One issue per subject that needs attention or was confirmed resolved in the analysis. A subject that
fails again after it was confirmed resolved is open again: the newest failure decides its `state`, its
`lastFailure` and its `next`, while `lastConfirmed` and `firstFailureUtc` keep what came before.

| Field | Meaning |
|---|---|
| `subjectKey` | stable inside the scope: `app:<appId>:<device|user>`, `imeCheckIn:device`, `mdmSync:<enrollment>`, `setting:<enrollment>:<settingHash>:<operation>`. A setting's hash is taken over the full path, so the identity holds while the shown token is masked. |
| `type` | `win32Install`, `win32Removal`, `win32Detection`, `imeCheckIn`, `mdmSync`, `configurationSetting`; schema 1.1 adds, in the support package only, `msiInstall`, `msixInstall` (a failed MSI or MSIX line-of-business app, with its code), `remediation` (a remediation whose detection or remediation script failed, with the exit code; never script output) and `esp` (an Enrollment Status Page item that failed or is still in progress; an item still in progress can be a stale key the Enrollment Status Page left behind on a device that is otherwise healthy, so read it with the areas). The list is closed: adding a type is a minor schema change. |
| `title` | one plain sentence, from a fixed text per rule (no log text) |
| `name` | the app's name (a visible scope only), or the setting's shown token (no GUID segment, at most 80 characters, as on the health view); a Win32 app's name is in the support package only, and empty in the live answer |
| `revision`, `intent` | for an app: the revision and the wanted state (`install` or `remove`) |
| `lastFailure` | the last failed attempt: `utc`, `phase`, `codes` (each with `value` and `meaning`), `eventId` |
| `lastConfirmed` | the last confirmed state of the subject: `utc`, `state`, `evidenceLevel`, `eventId`; empty when none |
| `postCheck` | after a step from this issue: `actionRunId` (the run ID of that `RunAction`, the same the caller sees in its `Accepted` and `Completed` and as `StatusInfo.LastResultRunId`), `startedUtc`, `state` (`confirmed`, `notConfirmed`, `unknown`), `reason`, `measuredUtc` |
| `state` | `failing`, `lastFailedStateUnknown`, `waiting`, `inProgress`, `resolved`, `resolvedAfterStep`. The list is closed: adding a state is a minor schema change. |
| `evidenceLevel` | `confirmed` (a positive observation of the wanted state), `observed` (from a trusted source, not yet confirmed), `advisory` (a source whose writer cannot be verified; it never closes an issue on its own) |
| `attempts` | distinct failed attempts (a repeated line inside one attempt counts once); `attemptsLowerBound` when coverage was incomplete |
| `firstFailureUtc`, `lastFailureUtc` | over the read range |
| `eventIds` | the events behind the issue (at most 20; `GetEvidence` by `SubjectKey` pages through all of them) |
| `next` | at most one: `{ "kind": "action", "action": ... }`, `{ "kind": "wait", "untilUtc": ... }`, `{ "kind": "handOver", "reason": ... }`, `{ "kind": "support", "text": ... }` (schema 1.1: a step without an action of this product, as one short sentence for the technician) or `{ "kind": "none" }`. `action` is always an action name of the `RunAction` contract; in schema 1.0 only `RetryAppsAndPolicies`; schema 1.1 areas also name `SyncClock` and `FreeDiskSpace`. A reader offers only actions it allows and shows the others as no step. |
| `settingPath` | schema 1.1, `configurationSetting`, support package only (never in the live answer): the setting's CSP path in plain text, cut to 300 characters (the same `./Device/` scope and filter as the issue) |
| `productCode`, `packageFamilyName` | schema 1.1: the MSI product code (lower case, no braces) or the MSIX package family name |
| `exitCode` | schema 1.1, `remediation`: the failing script's exit code; `lastFailure.phase` says which script (`detect`, `remediate`, `postDetect`) |
| `detectionRules` | schema 1.2, support package only (never in the live answer): for a Win32 app that installed but is not detected, each of its detection rules checked read-only on this device (below). The package adds a `win32Detection` issue for such an app when the analysis has no issue for it yet. |
| `detectionRulesUtc` | schema 1.2, with `detectionRules`: when the Intune Management Extension logged the rule list that was checked |

### Detection rules

Schema 1.2, in the support package only. The rules come from the Intune Management Extension's own
policy list in its logs (the newest list of the last 7 days that names the app). The service checks
each one as SYSTEM, read-only: a registry rule in HKLM only, in the registry view the rule's 32-bit
setting asks for; a file rule with its environment variables expanded as the service has them (for
a 32-bit rule on 64-bit Windows as a 32-bit process sees it: `%ProgramFiles%` is
`%ProgramFiles(x86)%`, the Windows folder's `System32` is `SysWOW64` except the folders WOW64 does not
redirect, and `Sysnative` is `System32`), without following a link; an MSI rule through Windows Installer's product state and version. A detection script is never
read or run: its last run in the IME log stands for it. When Windows PowerShell refused to run the
script from that file (it is not signed while a policy allows only signed scripts, scripts are
disabled, or PowerShell ran it in ConstrainedLanguage mode), the script rule is `notChecked` and its
`found` names that refusal: the script never ran, so it says nothing about the app. The IME runs an
app's requirement script from the same file name, and only its app log says which script it saved
before a run. That log is kept for minutes where the agent log keeps a day, so the engine pairs the
newest runs of a file with the app log's saves (`detectkind` is `detection` for such a run) and a
run the app log no longer covers is named as one of the app's detection or requirement script. A
requirement run never stands for the detection script. When the app is known to have a requirement
script (the app log saved one from that file, or the IME says its requirement script decided), a run
the app log does not name proves nothing about the app (`detectmayreq` is `yes`, its script rule is
`notChecked`). The agent's runs
are taken in the order it wrote them: a run in the user's session is written in the user's own time
zone, and a paired run gets the app log's time; a run is paired with a save in another clock only
when its own time is out of the agent's order. When PowerShell refused the requirement script of the app's revision
(`reqrefused`, `requtc`), an app the IME calls not applicable because of its requirement script
says that its requirement script was blocked (or, for a refused run the logs no longer name, that a script of this app was blocked) and needs attention, also when the list of at most 150 apps is cut. A rule for the user's own registry hive or
profile folders is `notChecked`, as is a file rule that compares anything but existence or a version.

| Field | Meaning |
|---|---|
| `index` | the rule's place in the app's rule list, from 1 |
| `kind` | `registry`, `file`, `msi`, `script` or `other` (a rule type this version does not know). The list is closed: adding a kind is a minor schema change. |
| `what` | what the rule looks for, in words, with the value it compares (from the rule itself) |
| `result` | `pass`, `fail` or `notChecked`. The list is closed. |
| `found` | what the device holds, in words. The data of a registry value appears only where the rule compares that exact value of that exact key. |
| `nearMisses` | keys, paths or value names that exist and differ from the rule's by a typo or two, best first, each with its number of typos: per name at most 2 (1 for a name of 4 characters or fewer), at most 4 over the whole path; also the same key in the other registry view. Names only, never data. |

At most 10 rules per issue, at most 5 near misses per rule, every text at most 300 characters,
user profile paths shortened. The search for near misses is bounded by time (2 seconds per app, 10
seconds in all, after at most 5 seconds of reading the IME logs), by the keys and folders it lists
(400 per app) and by depth (16 levels), so a list can be incomplete; it never follows a link. A key
the service may not read is `notChecked`, never "does not exist".

## Events

| Field | Meaning |
|---|---|
| `eventId` | unique inside the analysis |
| `subjectKey`, `attemptId` | the subject, and the attempt or session the event belongs to (empty when it cannot be assigned) |
| `utc`, `sourceOrder` | the event's own time, and its position in the source (for equal times) |
| `source` | `imeLog`, `mdmAdminLog`, `appState` |
| `sourceRef` | a file: its family, the file's generation (name, creation time, length when read) and the line's byte offset. An event log: the channel, the log's generation and the record ID. |
| `phase`, `outcome` | from the rule (`download`, `install`, `detect`, `checkIn`, `syncSession`, `apply`, ...; `succeeded`, `failed`, `started`, `retryPlanned`, ...) |
| `ruleId`, `confidence` | the rule that recognised it, and `high`, `medium` or `low` |
| `parts` | the parts of the line a rule allows to be shown: each `{ "kind": ..., "value": ... }` with kinds such as `component`, `code`, `bytes`, `percent`, `appName`, `settingToken`, `operation`, `enrollment`. Never free text. |
| `withheld` | `true` when the line matched no rule that allows parts: only the time, source and reference are given |

## Areas

Schema 1.1. One entry per area of the device or of the user, each with a verdict a technician can
act on. Only the support package carries areas; the live diagnosis route (`GetDiagnosis`) leaves
them out, because the readouts behind them need dsregcmd and other reads that do not fit a step's
time budget, and a live caller already has the device readouts through `GetStatus`.

| Field | Meaning |
|---|---|
| `area` | a stable id from the list below |
| `verdict` | `ok`, `warning`, `problem`, `unknown` or `notCollected` (below) |
| `summary` | one plain English sentence for a technician; no log text |
| `evidence` | at most 8 parts `{ "kind": ..., "value": ... }`; each value at most 300 characters, without control characters |
| `measuredUtc` | when the facts were read; left out for `notCollected` |
| `next` | as for an issue: `none`, `action` or `support` |

Area ids. The list is closed: a reader may rely on it, and adding an id is a minor schema change.

| Id | Read by | Meaning |
|---|---|---|
| `join` | engine | how the device is joined: Microsoft Entra joined, hybrid joined, domain only or not joined (dsregcmd's device section; the hybrid join's error phase and client error code when shown) |
| `imeService` | engine | the Intune Management Extension service: running, stopped or not installed |
| `mdmCertificate` | engine | the Intune MDM device certificate and its days left (under 60 a warning, under 30 or expired a problem) |
| `lastSync` | engine | the end of the last successful MDM sync session of the enrollment and its age (up to a day OK, up to a week a warning, older a problem) |
| `bitLocker`, `tpm`, `secureBoot`, `firewall`, `clock` | engine, from the readouts the service reads as SYSTEM for the status | BitLocker on the OS volume, the TPM, Secure Boot, Windows Firewall per profile, and the clock against its time source (a minute off a warning, 5 minutes a problem; a clock that was not measured is never `ok`). The clock's `source` is a fixed word, never a host name: `domainHierarchy`, `ntpServer`, `hyperV`, `local` or `other` |
| `freeSpace` | engine | free space on the system drive (under 15 GB a warning, under 5 GB a problem) |
| `restartPending` | engine | a restart Windows servicing waits for, or one a repair of this product needs; the evidence names the source (`source`, `since`, `by`), and an `ok` names what it rests on (`servicing`, `repairMarker`: `none` or `beforeLastStart`, `lastStartUtc`) |
| `signInToken` | app | the user's single sign-on token (PRT): present or missing, and when it was last renewed |
| `windowsHello` | app | Windows Hello for Business for the user, with dsregcmd's facts as yes or no (never the key ID) |
| `connectivity` | app | the device management connection (manage.microsoft.com, port 443) through the user's own route, from the app's last health check. Its `result` is a fixed word, never a proxy or redirect host: `reachable`, `inspected`, `userOnly`, `redirected`, `blocked` or `unknown`. An answer through the machine proxy alone, while the user's own route did not answer, is `unknown`: the user's route is not confirmed |

Verdicts, also a closed list:

| Verdict | Meaning |
|---|---|
| `ok` | as expected |
| `warning` | needs attention |
| `problem` | stops management or sign-in from working as intended |
| `unknown` | the source was read, and what it said allows no verdict |
| `notCollected` | the source was not read here: it could not be collected, or the other context reads it (the device's analysis lists `signInToken` and `windowsHello` as `notCollected`; the app's `diagnosis/user.json` has them) |

The thresholds are the ones of the app's health view; both use the same rules. An `ok` always
carries the evidence it rests on. An area whose own read fails is `unknown` with a summary that it
could not be read; the other areas stay.

## Coverage

One entry per source family:

| Field | Meaning |
|---|---|
| `source` | `imeLog/<family>` (for example `imeLog/AppWorkload`), `mdmAdminLog`, `appState` |
| `availableOldestUtc`, `availableNewestUtc` | what the device still holds, when known |
| `readOldestUtc`, `readNewestUtc` | what this analysis read |
| `filesRead`, `filesSkipped`, `bytesRead`, `recordsRead`, `recordsSkipped` | as counted |
| `skipped` | reasons with counts: `rotated`, `readError`, `timeLimit`, `volumeLimit`, `unknownFormat`, `privacyScope`, `transportLimit`, `notReadYet` |
| `unassignedErrorLines` | error lines no rule could assign: quality information about the source, never an issue |
| `lowerBound` | `true` when a count above is known to be incomplete |

## The snapshot in the support package

The support package holds the same analysis as one file, for looking back when the device is
offline: `diagnosis/analysis.json`, the header, the issues, the coverage and the events of the
issues, in this schema, for the package's own scope (the requesting user and the device). From
schema 1.1 it explains an offline device on its own: the header names the device (`device`) and
the parts that could not be collected (`missing`), the `areas` give the device's state, and the
issues also hold the package's failed MSI and MSIX apps, remediations and Enrollment Status Page
items, and the app's name on a Win32 app issue. From schema 1.2 an app that installed but is not
detected also carries its checked detection rules (`detectionRules`).

The engine writes it after the app and remediation tables, so it holds their failures; `missing`
then names what was missing up to that point (the MDM diagnostics, the IME logs, dsregcmd, the
tables). Two things can still go missing later and are named only in `PackageIndex.txt` and the
run's result: this product's own logs, which are copied last, and a file the zip had to leave out.
Each part of the analysis is built on its own: issues from a state table that fail are left out and
named in `missing` (as `diagnosis/analysis.json: remediation issues`, for one), and device facts
that fail leave out `device`.

The app adds `diagnosis/user.json` when it saves the package: the same shape, with the header
(`scope` `user`) and the areas `signInToken`, `windowsHello` and `connectivity` only, from what the
app's last health check read in the user's context. It starts no new network check: without a
health check its connectivity area is `notCollected`, and an area whose source could not be read
is `notCollected` too, rather than a missing file. It never holds the user name, the sign-in name,
a SID or a profile path. An entry of that name from the service is never copied. When the app
cannot build it, the package is saved without it and the app names it among what was not added.

For a person without tools the app also adds `Diagnosis.html` at the top of the package, one page
made from the two entries, and appends a short "Diagnosis" section to the copy of `HealthReport.txt`
in the package. The JSON entries stay the source: the page and the section are readable views, not
part of this contract, and their layout and wording can change in any version. A reader of the
package reads the JSON.

Each entry is at most 4 MiB before compression; above it the oldest events are left out, then the
last issues, each counted in the header; the header and the areas are never left out. Both entries
are compressed with Deflate (ZIP method 8), as the other text entries of the package, and the
package never uses ZIP64. A reader of the package reads these files and never classifies the logs
itself, so there is one rule set.

## What the answer never holds

Command lines, script content, script output, policy values, tokens, full URLs, user profile
paths, user names or other identifying user data, the evidence of another user's scope, and the
raw text of a line. The support package stays the explicit route to raw files
([it-support-guide.md](it-support-guide.md)).
