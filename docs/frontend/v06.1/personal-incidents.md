# Personal Build verification incidents

The run view and `observe run-incidents TASK RUN` call `GET /api/v1/workspaces/{workspace}/self/incidents?task=TASK&run=RUN`. A current linked engineer needs active membership and exact current source assignment, with the immutable registered run and its source revision tied to the same requester. The response includes at most 25 attributed failures, with a bounded lookback of 257 run events, checked time and coverage. A missing result gives no account of other incident families or history outside retention.

The canonical trigger is a confirmed stock Build verification failure emitted with a matching terminal settlement. The scheduler derives the recipient from the governed registration in that transaction. Disclosure checks the exact event, terminal settlement, named recipient and versioned task registration. It persists delivery intent and keeps the scheduler, retention and applicable credential epoch authority current during the bounded handoff.

Earlier verification events and workspace policy incidents that lack exact recipient provenance remain excluded. A workspace rule's task baseline cannot supply either participant or run authority. Existing recovery and unresolved-dispatch surfaces retain their separate purposes.
