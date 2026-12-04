using System.Collections.Immutable;
using System.Text.Json;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Workflows;

var workspace = G(100); var from = new DateTimeOffset(2026, 11, 2, 0, 0, 0, TimeSpan.Zero); var cutoff = from.AddDays(35);
var sequence = 10000;
var cases = new (string Name, Action Run)[]
{
    ("CanonicalWorkedCaseIncludesUnsuccessfulAttempts", Worked),
    ("PartialMeteringKeepsKnownSubtotalWithoutRatio", Partial),
    ("ZeroAcceptedIsNotZeroEfficiency", Zero),
    ("CacheCountedOnceAndReasoningSubset", Cache),
    ("IncompatibleAndUnknownCohortsSuppressRatios", Incompatible),
    ("SourceGeneratedStructuralReplayIsIdempotent", Replay),
    ("CorrectionLateObservationAndOriginalRequester", Correction),
    ("ForkMissingTargetAndChangedReplayFailClosed", Conflicts),
    ("DistinctHumanAdoptionAndRepeat", Adoption),
    ("AccumulatedEligibilityUnionAndConflictingIntervals", Eligibility),
    ("MatureRegressionDenominatorAndUnknownFollowup", Regression),
    ("OwnerDecisionAndInfrastructureAreNotInputGaps", Causes),
    ("InitialRevisionReadinessAndTemplateVersions", Intake),
    ("MissingFirstReviewNotFirstPass", FirstReview),
    ("ReviewedBuildModeDoesNotRewriteFirstMode", ModeSwitch),
    ("EvidenceRankedReproduceFirstCoaching", Coaching),
    ("SparseAndCleanCohortsAllowZeroSuggestions", Sparse),
    ("NegativeAndOverflowUsageRejected", InvalidUsage),
    ("QueryEnumAndBoundsValidated", Validation),
    ("VersionedExternalOutcomeAndAggregateInterchange", Extensions),
    ("SubjectFreshnessCannotRevealPeerActivity", SubjectScope),
    ("AmbiguousAdmissionAndCorrectionIdentityRejected", Identity),
    ("ConfirmedLinkRequiresCorrectionToRemove", LinkCorrection),
    ("FollowUpBindsExactAcceptedRun", RunBinding)
};
var failures = 0;
foreach (var test in cases)
{
    try { test.Run(); Console.WriteLine("OUTCOME PASS " + test.Name); }
    catch (Exception e) { failures++; Console.WriteLine("OUTCOME FAIL " + test.Name + ": " + e.Message); }
}
Console.WriteLine($"T08 outcome checks: {cases.Length - failures} passed, {failures} failed, 0 skipped.");
return failures == 0 ? 0 : 1;

Guid G(int id) => new(id, 0, 0, new byte[8]);
void Check(bool value, string message = "assertion") { if (!value) throw new Exception(message); }
void Reject(Action action)
{
    try { action(); } catch (Exception e) when (e is ArgumentException or InvalidOperationException or OverflowException or JsonException) { return; }
    throw new Exception("Expected rejected evidence");
}
OutcomeSignal Event(Guid task, OutcomeSignalKind kind, DateTimeOffset? at = null) =>
    new(workspace, "fixture-v1", G(sequence++), 1, at ?? from.AddDays(1), at ?? from.AddDays(1), task, kind, G(1), G(sequence++), Run: kind is OutcomeSignalKind.Review or OutcomeSignalKind.FollowUp ? task : null);
OutcomeSignal Admission(Guid task, Guid? requester = null, DateTimeOffset? at = null, WorkflowMode mode = WorkflowMode.Build) =>
    Event(task, OutcomeSignalKind.Admission, at) with { Admission = new(requester ?? G(1), G(2), mode, "v1", OutcomeWorkType.Bug, OutcomeRisk.Low, true) };
OutcomeSignal Review(Guid task, OutcomeDisposition disposition, DateTimeOffset? at = null, int submission = 1, WorkflowMode mode = WorkflowMode.Build) =>
    Event(task, OutcomeSignalKind.Review, at ?? from.AddDays(2)) with { Review = new(disposition, true, submission, ReviewedMode: mode) };
OutcomeMembership[] Members() => Enumerable.Range(1,10).Select(i => new OutcomeMembership(workspace, G(i), from.AddDays(-14), from.AddDays(70), true, true)).ToArray();
OutcomeReport Build(IEnumerable<OutcomeSignal> events, IEnumerable<OutcomeMembership>? members = null, Guid? subject = null, DateTimeOffset? asOf = null) =>
    OutcomeProjection.Build(new(workspace, from, from.AddDays(7), asOf ?? cutoff, subject), events, members ?? Members());
List<OutcomeSignal> Fixture()
{
    using var fixture = JsonDocument.Parse(File.ReadAllBytes(args[0]));
    var result = new List<OutcomeSignal>(); var id = 1000;
    foreach (var task in fixture.RootElement.GetProperty("tasks").EnumerateArray())
    {
        var taskId = G(id++); result.Add(Admission(taskId));
        var disposition = task.GetProperty("outcome").GetString() switch { "accepted" => OutcomeDisposition.Accepted,
            "rejected" => OutcomeDisposition.Rejected, "cancelled" => OutcomeDisposition.Cancelled, _ => OutcomeDisposition.Open };
        result.Add(Review(taskId, disposition));
        foreach (var attempt in task.GetProperty("attempts").EnumerateArray())
            result.Add(Event(taskId, OutcomeSignalKind.Attempt) with { Attempt = new(G(sequence++), attempt.GetProperty("input_tokens").GetInt64(),
                attempt.GetProperty("output_tokens").GetInt64(), "fixture-model-v1", OutcomeTokenSemantics.CacheIncludedInInput) });
    }
    return result;
}
void Worked()
{
    var report = Build(Fixture());
    Check(report.Outcomes.Admitted == 12 && report.Outcomes.Accepted == 8 && report.Outcomes.Rejected == 2 && report.Outcomes.Cancelled == 1 && report.Outcomes.Open == 1);
    Check(report.Metering.KnownAttempts == 14 && report.Metering.ExpectedAttempts == 14 && report.Metering.KnownTokens == 96000);
    Check(report.Metering.TokensOnUnacceptedTasks == 24000 && report.Metering.TokensPerAcceptedTask == 12000);
    Check(report.Provisional && report.Readiness.Unknown == 12);
}
void Partial()
{
    var events = Fixture(); var index = events.FindLastIndex(e => e.Attempt is not null);
    events[index] = events[index] with { Attempt = events[index].Attempt! with { OutputTokens = null } };
    var report = Build(events);
    Check(report.Metering.KnownAttempts == 13 && report.Metering.ExpectedAttempts == 14 && report.Metering.KnownTokens == 94900 && report.Metering.TokensPerAcceptedTask is null);
}
void Zero()
{
    var events = Fixture().Select(e => e.Review?.Disposition == OutcomeDisposition.Accepted ? e with { Review = e.Review with { Disposition = OutcomeDisposition.Open } } : e);
    Check(Build(events).Metering.TokensPerAcceptedTask is null && Build(events).Outcomes.Accepted == 0);
}
void Cache()
{
    var task = G(2000); var attempt = Event(task, OutcomeSignalKind.Attempt) with { Attempt = new(G(2001), 100, 40, "model-v1", OutcomeTokenSemantics.CacheIncludedInInput, 60, 10) };
    Check(Build([Admission(task), Review(task, OutcomeDisposition.Accepted), attempt]).Metering.KnownTokens == 140);
    attempt = attempt with { Attempt = attempt.Attempt! with { InputTokens = 40, Semantics = OutcomeTokenSemantics.CacheSeparateFromInput } };
    Check(Build([Admission(task), Review(task, OutcomeDisposition.Accepted), attempt]).Metering.KnownTokens == 140);
    Check(!OutcomeProjection.Validate(attempt with { Attempt = attempt.Attempt! with { Semantics = OutcomeTokenSemantics.CacheIncludedInInput } }));
    Check(!OutcomeProjection.Validate(attempt with { Attempt = attempt.Attempt! with { ReasoningOutputTokens = 41 } }));
    Check(Build([Admission(task), Review(task, OutcomeDisposition.Accepted), attempt with { Attempt = attempt.Attempt! with { Estimated = true } }]).Metering.TokensPerAcceptedTask is null);
}
void Incompatible()
{
    var events = Fixture(); var index = events.FindIndex(e => e.Attempt is not null);
    events[index] = events[index] with { Attempt = events[index].Attempt! with { Regime = "other-model-v1" } };
    Check(Build(events).Metering.State == "incompatible-regimes");
    events = Fixture(); index = events.FindIndex(e => e.Admission is not null);
    events[index] = events[index] with { Admission = events[index].Admission! with { Risk = OutcomeRisk.High } };
    Check(Build(events).Metering.State == "incompatible-cohorts");
    events[index] = events[index] with { Admission = events[index].Admission! with { Risk = OutcomeRisk.Unknown } };
    Check(Build(events).Metering.State == "unknown-cohort");
}
void Replay()
{
    var events = Fixture(); var duplicate = JsonSerializer.Deserialize(JsonSerializer.Serialize(events[2], OutcomeJsonContext.Default.OutcomeSignal), OutcomeJsonContext.Default.OutcomeSignal)!;
    events.Add(duplicate); var report = Build(events.AsEnumerable().Reverse());
    Check(report.Metering.KnownTokens == 96000 && report.Metering.ExpectedAttempts == 14 && report.Outcomes.Admitted == 12);
    var json = JsonSerializer.Serialize(report, OutcomeJsonContext.Default.OutcomeReport);
    Check(JsonSerializer.Deserialize(json, OutcomeJsonContext.Default.OutcomeReport)!.Metering.TokensPerAcceptedTask == 12000);
    Check(!JsonSerializer.IsReflectionEnabledByDefault);
    Reject(() => JsonSerializer.Deserialize(JsonSerializer.Serialize(events[2], OutcomeJsonContext.Default.OutcomeSignal).TrimEnd('}') + ",\"rawPrompt\":\"forbidden\"}", OutcomeJsonContext.Default.OutcomeSignal));
}
void Correction()
{
    var events = Fixture(); var first = events.First(e => e.Review?.Disposition == OutcomeDisposition.Accepted);
    events.Add(Review(first.Task, OutcomeDisposition.Rejected, from.AddDays(4)) with { Supersedes = first.EventId });
    events.Add(Admission(first.Task, G(9), from.AddDays(5), WorkflowMode.Assist));
    events.Add(Review(first.Task, OutcomeDisposition.Accepted, from.AddDays(6)) with { ObservedAt = cutoff.AddDays(1) });
    events.Add(Admission(first.Task) with { Workspace = G(999) });
    var report = Build(events.AsEnumerable().Reverse());
    Check(report.Outcomes.Admitted == 12 && report.Outcomes.Accepted == 7);
    var task = report.Tasks.Single(t => t.Task == first.Task);
    Check(task.Requester == G(1) && task.OwnerAtIntake == G(2) && task.FirstMode == WorkflowMode.Build && task.Modes.Length == 2);
}
void Conflicts()
{
    var events = Fixture(); var first = events.First(e => e.Review is not null);
    var correction = Review(first.Task, OutcomeDisposition.Rejected, from.AddDays(3)) with { Supersedes = first.EventId };
    Reject(() => Build([..events, correction, correction with { EventId = G(sequence++) }]));
    Reject(() => Build([..events, correction with { Supersedes = G(999999) }]));
    Reject(() => Build([..events, first with { Review = first.Review! with { MaterialRework = true } }]));
    Reject(() => Build([..events, correction with { Task = G(12345) }]));
}
void Adoption()
{
    var events = new List<OutcomeSignal>();
    foreach (var person in new[] {1,2,3,4}) events.Add(Admission(G(3000+person), G(person), from.AddDays(-2)));
    foreach (var person in new[] {1,2,3,5,6,7}) events.Add(Admission(G(3100+person), G(person)));
    events.Add(Admission(G(3200), G(8)) with { Admission = new(G(8), G(8), WorkflowMode.Build, "v1", HumanInitiated:false) });
    events.Add(Admission(G(3201), G(9)) with { Admission = new(G(9), G(9), WorkflowMode.Build, "v1", HumanInitiated:true, Synthetic:true) });
    events.Add(Admission(G(3202), G(11)));
    var members = Members().Append(new(workspace,G(11),from.AddDays(-14),null,true,false));
    var report = Build(events,members);
    Check(report.Adoption.EligibleHumans == 10 && report.Adoption.ActiveHumans == 6 && report.Adoption.ActiveRate == .6m);
    Check(report.Adoption.RepeatEligibleHumans == 4 && report.Adoption.RepeatActiveHumans == 3 && report.Adoption.RepeatRate == .75m);
}
void Eligibility()
{
    var intervals = new[] { new OutcomeMembership(workspace,G(1),from,from.AddHours(12),true,true),
        new(workspace,G(1),from.AddHours(12),from.AddDays(1),true,true), new(workspace,G(2),from,from.AddHours(23),true,true) };
    Check(Build([Admission(G(3300),G(1),from.AddHours(2))], [..intervals,intervals[0]]).Adoption.EligibleHumans == 1);
    Reject(() => Build([], [..intervals, new OutcomeMembership(workspace,G(1),from.AddHours(1),from.AddHours(2),false,true)]));
}
void Regression()
{
    var events = new List<OutcomeSignal>();
    for (var i=0;i<8;i++)
    {
        var task=G(4000+i); events.Add(Admission(task)); var acceptedAt=i<6?from.AddDays(2):cutoff.AddDays(-2);
        events.Add(Review(task,OutcomeDisposition.Accepted,acceptedAt));
        events.Add(Event(task,OutcomeSignalKind.FollowUp,cutoff) with { FollowUp=new(cutoff,i==0,true,i==0) });
    }
    var report=Build(events); Check(report.Regressions.MatureAcceptedBuild==6 && report.Regressions.ConfirmedLinkedRegressions==1 && report.Regressions.ImmatureAcceptedBuild==2 && report.Regressions.Rate==1m/6);
    events.RemoveAll(e=>e.Task==G(4001) && e.FollowUp is not null);
    Check(Build(events).Regressions.UnknownFollowUp==1 && Build(events).Regressions.MatureAcceptedBuild==5);
}
void Causes()
{
    var task=G(4100); var events=new[] { Admission(task), Event(task,OutcomeSignalKind.Clarification) with { Clarification=new(OutcomeCause.OwnerDecision,from.AddDays(1)) },
        Event(task,OutcomeSignalKind.Clarification) with { Clarification=new(OutcomeCause.InfrastructureRetry,from.AddDays(1)) } };
    var report=Build(events); Check(report.Readiness.InitialInputGapTasks==0 && report.Readiness.OwnerDecisionTasks==1 && report.Readiness.InfrastructureRetryTasks==1 && report.Readiness.UnresolvedWaits==2);
}
void Intake()
{
    var task=G(4200); var events=new List<OutcomeSignal> { Admission(task), Event(task,OutcomeSignalKind.Intake) with { Intake=new("v1",OutcomeReadiness.MissingRequiredInput,"bug-v1",true,true,new(OutcomeTemplateKind.Fork,"variant","v2","bug","v1")) },
        Event(task,OutcomeSignalKind.Intake,from.AddDays(3)) with { Intake=new("v2",OutcomeReadiness.Ready,"bug-v2") }, Admission(G(4201)) };
    var report=Build(events); Check(report.Readiness.MissingRequiredInput==1 && report.Readiness.Ready==0 && report.Readiness.Unknown==1);
    Check(report.Templates.Any(t=>t.Kind==OutcomeTemplateKind.Fork && t.Version=="v2") && report.Templates.Any(t=>t.Kind==OutcomeTemplateKind.Unknown));
}
void FirstReview()
{
    var task=G(4300); var report=Build([Admission(task),Review(task,OutcomeDisposition.Accepted,submission:2)]);
    Check(report.Outcomes.FirstPassAccepted==0 && report.Outcomes.FirstReviews==0 && report.Outcomes.UnknownFirstReview==1 && report.Outcomes.FirstPassRate is null);
}
void ModeSwitch()
{
    var task=G(4400); var events=new[] { Admission(task,mode:WorkflowMode.Analyze), Admission(task,at:from.AddDays(2),mode:WorkflowMode.Build),
        Review(task,OutcomeDisposition.Accepted,from.AddDays(3)), Event(task,OutcomeSignalKind.FollowUp,cutoff) with { FollowUp=new(cutoff,false,false) } };
    var report=Build(events); Check(report.Tasks.Single().FirstMode==WorkflowMode.Analyze && report.Regressions.MatureAcceptedBuild==1);
    events[2]=events[2] with {Review=events[2].Review! with {ReviewedMode=WorkflowMode.Analyze}};
    Check(Build(events).Regressions.MatureAcceptedBuild==0);
}
List<OutcomeSignal> CoachingFixture()
{
    var events=new List<OutcomeSignal>();
    for(var i=0;i<10;i++)
    {
        var task=G(5000+i); events.Add(Admission(task,G(i%5+1))); events.Add(Review(task,OutcomeDisposition.Accepted));
        events.Add(Event(task,OutcomeSignalKind.Attempt) with {Attempt=new(G(sequence++),100,50,"model-v1",OutcomeTokenSemantics.CacheIncludedInInput)});
        events.Add(Event(task,OutcomeSignalKind.FollowUp,cutoff) with {FollowUp=new(cutoff,i<3,true,i<3)});
    }
    return events;
}
void Coaching()
{
    var report=Build(CoachingFixture()); var suggestion=report.Suggestions.Single();
    Check(suggestion.RuleId=="reproduce-first-v1" && suggestion.AffectedTasks==3 && suggestion.Denominator==10 && suggestion.Tasks.Length==3 && suggestion.Evidence.Length==3);
    Check(suggestion.Action.Contains("failing reproducing test") && suggestion.Limitation.Contains("does not establish") && !report.Suggestions.Any(s=>s.RuleId=="initial-bug-evidence-v1"));
    Check(report.Suggestions.Length<=5);
}
void Sparse()
{
    Check(Build(Fixture()).Suggestions.IsEmpty);
    Check(Build(CoachingFixture().Where(e=>e.Task!=G(5009))).Suggestions.IsEmpty);
    Check(Build(CoachingFixture(),subject:G(1)).Tasks.Length==2 && Build(CoachingFixture(),subject:G(1)).Suggestions.IsEmpty);
}
void InvalidUsage()
{
    var task=G(6000); var attempt=Event(task,OutcomeSignalKind.Attempt) with {Attempt=new(G(6001),-1,1,"v1",OutcomeTokenSemantics.CacheIncludedInInput)};
    Check(!OutcomeProjection.Validate(attempt)); Reject(()=>Build([Admission(task),attempt]));
    Reject(()=>Build([Admission(task),attempt with {Attempt=attempt.Attempt! with {InputTokens=long.MaxValue}}]));
}
void Validation()
{
    Reject(()=>OutcomeProjection.Build(new(workspace,from.AddHours(1),from.AddDays(7).AddHours(1),cutoff),[],Members()));
    var task=G(6100); Check(!OutcomeProjection.Validate(Admission(task) with {Admission=new(G(1),G(2),(WorkflowMode)99,"v1")}));
    Reject(()=>Build(Enumerable.Repeat(Admission(task),OutcomeProjection.MaximumSignals+1)));
    Reject(()=>Build([],Enumerable.Repeat(Members()[0],OutcomeProjection.MaximumMembershipIntervals+1)));
}
void Extensions()
{
    var task=G(6200);
    var adapter=new ExternalFixtureAdapter(Review(task,OutcomeDisposition.Accepted));
    var first=adapter.ReadConfirmationsAsync(workspace,default).GetAwaiter().GetResult();
    var replay=adapter.ReadConfirmationsAsync(workspace,default).GetAwaiter().GetResult();
    var attempt=Event(task,OutcomeSignalKind.Attempt) with {Attempt=new(G(6201),100,40,"fixture-v1",OutcomeTokenSemantics.CacheIncludedInInput)};
    var report=Build([Admission(task),attempt,..first,..replay]);
    Check(adapter.Version==1 && report.Outcomes.Admitted==1 && report.Outcomes.Accepted==1 &&
        report.Outcomes.FirstReviews==1 && report.Tasks.Length==1 && report.Tasks[0].Evidence.Length==3 && report.Tasks[0].Evidence.Count(e=>e==first[0].Evidence)==1 &&
        report.Metering.ExpectedAttempts==1 && report.Metering.KnownTokens==140 && report.Metering.TokensPerAcceptedTask==140);
    var aggregate=new OutcomeAggregateExport(1,G(6300),report.Workspace,report.FromUtc,report.ToUtc,report.AsOfUtc,"outcomes-v1",
        report.Adoption.EligibleHumans,report.Adoption.ActiveHumans,report.Outcomes.Admitted,report.Outcomes.Accepted,
        report.Metering.KnownAttempts,report.Metering.ExpectedAttempts,report.Metering.KnownTokens,report.Metering.TokensPerAcceptedTask);
    var encoded=JsonSerializer.Serialize(aggregate,OutcomeJsonContext.Default.OutcomeAggregateExport);
    using var document=JsonDocument.Parse(encoded);
    var expected=new[]{"version","deliveryId","workspace","fromUtc","toUtc","asOfUtc","metricVersion","eligibleHumans","activeHumans","admittedTasks","acceptedTasks","knownAttempts","expectedAttempts","knownTokens","tokensPerAcceptedTask"};
    Check(document.RootElement.EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(expected.Order()));
    Check(document.RootElement.GetProperty("acceptedTasks").GetInt32()==1 && document.RootElement.GetProperty("knownTokens").GetInt64()==140);
    Check(!encoded.Contains(task.ToString("D"),StringComparison.OrdinalIgnoreCase) &&
        !encoded.Contains(first[0].Evidence!.Value.ToString("D"),StringComparison.OrdinalIgnoreCase));
}
void SubjectScope()
{
    var self=Admission(G(7000),G(1));
    var peer=Admission(G(7001),G(2),from.AddDays(3)) with {ObservedAt=cutoff};
    var report=Build([self,peer],subject:G(1));
    Check(report.WatermarkUtc==self.ObservedAt && report.Tasks.Length==1 && report.Outcomes.Admitted==1);
    Check(Build([peer],subject:G(1)).WatermarkUtc is null && Build([peer],subject:G(1)).Coverage=="unknown");
}
void Identity()
{
    var task=G(7100); var admission=Admission(task);
    Reject(()=>Build([admission,admission with {EventId=G(sequence++),Admission=admission.Admission! with {Requester=G(2)}}]));
    var review=Review(task,OutcomeDisposition.Accepted);
    Reject(()=>Build([admission,review,review with {EventId=G(sequence++),Supersedes=review.EventId,Review=review.Review! with {Submission=2}}]));
}
void LinkCorrection()
{
    var task=G(7200); var positive=Event(task,OutcomeSignalKind.FollowUp,cutoff) with {FollowUp=new(cutoff,true,true,true)};
    var negative=Event(task,OutcomeSignalKind.FollowUp,cutoff.AddDays(1)) with {FollowUp=new(cutoff.AddDays(1),false,false)};
    var events=new List<OutcomeSignal> {Admission(task),Review(task,OutcomeDisposition.Accepted),positive,negative};
    Check(Build(events,asOf:cutoff.AddDays(2)).Regressions.ConfirmedLinkedRegressions==1);
    events.Add(positive with {EventId=G(sequence++),Supersedes=positive.EventId,ObservedAt=cutoff.AddDays(1),FollowUp=new(cutoff,false,true)});
    Check(Build(events,asOf:cutoff.AddDays(2)).Regressions.ConfirmedLinkedRegressions==0);
}
void RunBinding()
{
    var task=G(7300); var oldReview=Review(task,OutcomeDisposition.Accepted);
    var oldFollow=Event(task,OutcomeSignalKind.FollowUp,cutoff) with {FollowUp=new(cutoff,true,true,true)};
    var current=Review(task,OutcomeDisposition.Accepted,oldReview.OccurredAt,2) with {Run=G(7301),EventId=G(1)};
    var events=new[] {Admission(task),oldReview,oldFollow,current};
    var report=Build(events);
    Check(report.Regressions.UnknownFollowUp==1 && report.Regressions.MatureAcceptedBuild==0 && report.Regressions.ConfirmedLinkedRegressions==0);
    var observed=oldFollow with {EventId=G(sequence++),Run=current.Run,FollowUp=new(cutoff,false,true)};
    report=Build([..events,observed]);
    Check(report.Regressions.MatureAcceptedBuild==1 && report.Regressions.ConfirmedLinkedRegressions==0);
    Check(Build([Admission(task),oldReview with {Run=null},oldFollow with {Run=null}]).Regressions.UnknownFollowUp==1);
    Check(!OutcomeProjection.Validate(oldFollow with {Run=Guid.Empty}));
    Reject(()=>Build([..events,oldFollow with {EventId=G(sequence++),Supersedes=oldFollow.EventId,Run=current.Run}]));
    Reject(()=>Build([..events,oldReview with {EventId=G(sequence++),Supersedes=oldReview.EventId,Run=current.Run}]));
}

sealed class ExternalFixtureAdapter(OutcomeSignal signal):IOutcomeConfirmationAdapter
{
    public int Version=>1;
    public Task<ImmutableArray<OutcomeSignal>> ReadConfirmationsAsync(Guid workspace,CancellationToken token)=>Task.FromResult(ImmutableArray.Create(signal));
}
