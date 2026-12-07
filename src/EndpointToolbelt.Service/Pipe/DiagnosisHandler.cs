using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using EndpointToolbelt.Protocol;
using EndpointToolbelt.Service.Rules;
using EndpointToolbelt.Service.State;

namespace EndpointToolbelt.Service.Pipe;

public sealed partial class RequestHandler
{
    private readonly DiagnosisStore _diagnoses;

    private static Response Reject(ResultCode code) => new() { Type = ResponseType.Rejected, Result = code };

    private static string CurrentScope(CallerContext caller)
    {
        if (!caller.IsTrustedServiceCaller) return caller.ScopeSid;
        var system = new WindowsTrustedCallerSystem();
        try { return TrustedCaller.ChooseScope(system.UserSessions(), system.ConsoleSessionId(), system.SessionUserSid).Sid; }
        catch (Exception) { return null; }
    }

    private void HandleDiagnosis(Request request, CallerContext caller, IResponseSink sink)
    {
        if (!_statusLimiter.TryAcquire(caller.Sid, StatusRequestsPerMinute))
        {
            sink.Send(Reject(ResultCode.RateLimited));
            return;
        }
        var scope = CurrentScope(caller);
        if (scope != caller.ScopeSid) { sink.Send(Reject(ResultCode.NotFound)); return; }
        if (request.Type != RequestType.StartDiagnosis)
        {
            var code = _diagnoses.Find(caller.Sid, scope, request.AnalysisId, out var existing);
            if (code != ResultCode.Completed) { sink.Send(Reject(code)); return; }
            var answer = request.Type == RequestType.GetDiagnosis ? Summary(existing) : Evidence(existing, request);
            sink.Send(CurrentScope(caller) == scope ? answer : Reject(ResultCode.NoLongerAvailable));
            return;
        }
        var further = request.Depth == "further";
        if (further ? !DiagnosisParameters.IsAnalysisId(request.AnalysisId) || request.Reuse :
            request.Depth != "recent" || !string.IsNullOrEmpty(request.AnalysisId))
        {
            sink.Send(Reject(ResultCode.InvalidRequest));
            return;
        }
        if (request.Reuse && _diagnoses.Reusable(caller.Sid, scope) is DiagnosisStore.Entry recent)
        {
            sink.Send(new Response { Type = ResponseType.Accepted, Result = ResultCode.Accepted, AnalysisId = recent.Header.AnalysisId });
            sink.Send(CurrentScope(caller) == scope ? Summary(recent) : Reject(ResultCode.NoLongerAvailable));
            return;
        }
        var reserved = _coordinator.ReserveDiagnosis(caller.Sid, out var reservation);
        if (reserved != ResultCode.Accepted) { sink.Send(Reject(reserved)); return; }
        Response completed;
        try
        {
            DiagnosisStore.Entry entry;
            bool created;
            DiagnosisAnalysis previous = null;
            if (further)
            {
                var code = _diagnoses.Find(caller.Sid, scope, request.AnalysisId, out entry);
                if (code != ResultCode.Completed) { sink.Send(Reject(code)); return; }
                previous = entry.Snapshot;
                if (previous?.Events.Any(e => !DiagnosisReferences.Available(e)) == true)
                {
                    sink.Send(Reject(ResultCode.NoLongerAvailable));
                    return;
                }
                created = entry.DepthSteps < 16;
                if (created)
                {
                    lock (entry)
                    {
                        entry.Header.Status = "running";
                        entry.Snapshot = null;
                    }
                }
            }
            else entry = _diagnoses.Start(caller.Sid, scope, scope == null ? "device" : "deviceAndUser", request.Reuse, out created);
            sink.Send(new Response { Type = ResponseType.Accepted, Result = ResultCode.Accepted, AnalysisId = entry.Header.AnalysisId });
            if (created)
            {
                try
                {
                    var snapshot = _coordinator.ReadDiagnosis(reservation, entry.Header.AnalysisId, scope, entry.DepthSteps + 1, entry.CreatedUtc);
                    _diagnoses.ApplyPostChecks(caller.Sid, scope, snapshot);
                    entry.DepthSteps++;
                    entry.Snapshot = snapshot;
                }
                catch (Exception)
                {
                    lock (entry)
                    {
                        if (previous == null) entry.Header.Status = "failed";
                        else entry.Snapshot = previous;
                    }
                }
            }
            completed = CurrentScope(caller) == scope ? Summary(entry) : Reject(ResultCode.NoLongerAvailable);
        }
        finally { _coordinator.ReleaseDiagnosis(reservation); }
        sink.Send(completed);
    }

    internal static Response Summary(DiagnosisStore.Entry entry)
    {
        lock (entry)
        {
            var snapshot = entry.Snapshot;
            var header = MessageFraming.Deserialize<DiagnosisHeader>(MessageFraming.Serialize(snapshot?.Header ?? entry.Header));
            var body = new DiagnosisAnalysis { Header = header, Issues = snapshot?.Issues?.ToList(), Coverage = snapshot?.Coverage };
            var response = new Response { Type = ResponseType.Diagnosis, Result = ResultCode.Completed, Diagnosis = body };
            while (MessageFraming.Serialize(response).Length > DiagnosisContract.MaxDiagnosisBytes)
            {
                if (body.Issues == null || body.Issues.Count == 0) return Reject(ResultCode.NoLongerAvailable);
                var drop = Math.Max(1, body.Issues.Count / 4);
                body.Issues.RemoveRange(body.Issues.Count - drop, drop);
                header.IssuesTruncated += drop;
            }
            return response;
        }
    }

    internal static Response Evidence(DiagnosisStore.Entry entry, Request request)
    {
        if (!DiagnosisParameters.IsValidEvidenceRequest(request)) return Reject(ResultCode.InvalidRequest);
        var snapshot = entry.Snapshot;
        if (snapshot == null) return Reject(ResultCode.Busy);
        var ids = new HashSet<string>(request.EventIds ?? new List<string>(), StringComparer.Ordinal);
        var matches = snapshot.Events.Where(e => string.IsNullOrEmpty(request.SubjectKey)
                ? ids.Contains(e.EventId) : e.SubjectKey == request.SubjectKey)
            .OrderBy(e => e.Source, StringComparer.Ordinal).ThenBy(e => e.SourceOrder).ToList();
        if (ids.Count > 0 && ids.Count != matches.Count) return Reject(ResultCode.NotFound);
        var start = 0;
        var prefix = entry.Header.AnalysisId + "_" + entry.DepthSteps.ToString(CultureInfo.InvariantCulture) + "_";
        if (!string.IsNullOrEmpty(request.Cursor) && (!request.Cursor.StartsWith(prefix, StringComparison.Ordinal) ||
            !int.TryParse(request.Cursor.Substring(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out start) ||
            start >= matches.Count)) return Reject(ResultCode.InvalidRequest);
        var page = new DiagnosisEvidencePage { AnalysisId = entry.Header.AnalysisId, Events = new List<DiagnosisEvent>(), NextCursor = "" };
        var response = new Response { Type = ResponseType.EvidencePage, Result = ResultCode.Completed, EvidencePage = page };
        for (var i = start; i < matches.Count && page.Events.Count < DiagnosisContract.MaxPageEvents; i++)
        {
            if (!DiagnosisReferences.Available(matches[i])) return Reject(ResultCode.NoLongerAvailable);
            page.Events.Add(matches[i]);
            page.NextCursor = i + 1 < matches.Count ? prefix + (i + 1).ToString(CultureInfo.InvariantCulture) : "";
            if (MessageFraming.Serialize(response).Length <= DiagnosisContract.MaxEvidenceBytes) continue;
            page.Events.RemoveAt(page.Events.Count - 1);
            if (page.Events.Count == 0) return Reject(ResultCode.NoLongerAvailable);
            page.NextCursor = prefix + i.ToString(CultureInfo.InvariantCulture);
            break;
        }
        return response;
    }
}
