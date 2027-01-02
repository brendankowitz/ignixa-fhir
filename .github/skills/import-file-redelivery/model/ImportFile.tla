----------------------------- MODULE ImportFile -----------------------------
(* One $import input file: deliveries of StreamingImportFileActivity, the batches they write to dbo.Resource,  *)
(* one client that updates a resource it has already read back, and the count the job completes with.          *)
(* SKILL.md maps each action to the code.                                                                      *)
EXTENDS Naturals, Sequences, FiniteSets

CONSTANTS
    N,                    \* accepted lines in the file
    HasId,                \* line numbers whose resource has an id
    BatchSize,
    MaxDeliveries,        \* times the file's task can be handed to a worker
    MaxUpdates,           \* client updates
    IdSource,             \* "random": the code, Guid.NewGuid(). "from-line": same id on every delivery
    Marker,               \* "none": the code. "with-merge": a line is recorded in the transaction that writes it,
                          \* and skipped later. "after-merge": recorded in a separate step after that
    CountSkipped,         \* a skipped line still counts as imported
    LiveLeaseCanExpire,   \* a paused worker can lose its task and still resume
    WriteBeforeResult     \* a worker returns only after its last batch

VARIABLES
    pc,         \* [delivery]: "none", "running", "done", "dead"
    next,       \* [delivery]: next line to write
    merged,     \* [delivery]: lines in the batch that MergeResources committed but CommitTransactionAsync has not
    count,      \* [delivery]: successCount
    lease,      \* the delivery that holds the task, 0 if none
    result,     \* the delivery whose result is in history, 0 if none
    recorded,   \* lines the marker holds
    history,    \* [id]: who wrote each version, oldest first. <<line, 0>> is a fixed id, <<line, d>> a random one
    updates,
    completed,
    lateWrite,
    total       \* output[0].count

vars == <<pc, next, merged, count, lease, result, recorded, history, updates, completed, lateWrite, total>>
Lines == 1..N
Deliveries == 1..MaxDeliveries
Ids == Lines \X (0..MaxDeliveries)
IdFor(l, d) == IF l \in HasId \/ IdSource = "from-line" THEN <<l, 0>> ELSE <<l, d>>

Init ==
    /\ pc = [d \in Deliveries |-> "none"]
    /\ next = [d \in Deliveries |-> 1]
    /\ merged = [d \in Deliveries |-> {}]
    /\ count = [d \in Deliveries |-> 0]
    /\ lease = 0 /\ result = 0
    /\ recorded = {}
    /\ history = [i \in Ids |-> <<>>]
    /\ updates = 0
    /\ completed = FALSE /\ total = 0
    /\ lateWrite = FALSE

Deliver(d) ==
    /\ result = 0 /\ lease = 0
    /\ pc[d] = "none" /\ \A e \in 1..(d - 1) : pc[e] # "none"
    /\ pc' = [pc EXCEPT ![d] = "running"]
    /\ lease' = d
    /\ UNCHANGED <<next, merged, count, result, recorded, history, updates, completed, lateWrite, total>>

Merge(d, size) ==
    /\ pc[d] = "running" /\ merged[d] = {}
    /\ next[d] + size - 1 <= N
    /\ LET batch == next[d]..(next[d] + size - 1)
           skipped == IF Marker = "none" THEN {} ELSE batch \cap recorded
           new == batch \ skipped
       IN /\ history' = [i \in Ids |->
                 IF \E l \in new : i = IdFor(l, d) THEN Append(history[i], "import") ELSE history[i]]
          /\ recorded' = IF Marker = "with-merge" THEN recorded \cup new ELSE recorded
          /\ lateWrite' = (lateWrite \/ (completed /\ new # {}))
          /\ merged' = [merged EXCEPT ![d] = IF CountSkipped THEN batch ELSE new]
    /\ next' = [next EXCEPT ![d] = @ + size]
    /\ UNCHANGED <<pc, count, lease, result, updates, completed, total>>

Commit(d) ==
    /\ pc[d] = "running" /\ merged[d] # {}
    /\ count' = [count EXCEPT ![d] = @ + Cardinality(merged[d])]
    /\ recorded' = IF Marker = "after-merge" THEN recorded \cup merged[d] ELSE recorded
    /\ merged' = [merged EXCEPT ![d] = {}]
    /\ UNCHANGED <<pc, next, lease, result, history, updates, completed, lateWrite, total>>

\* The first result deletes the task and enters history. A later one is refused, but its writes stay.
Return(d) ==
    /\ pc[d] = "running" /\ merged[d] = {}
    /\ next[d] = N + 1 \/ (~WriteBeforeResult /\ next[d] = N)
    /\ pc' = [pc EXCEPT ![d] = "done"]
    /\ IF result = 0 THEN result' = d /\ lease' = 0 ELSE UNCHANGED <<result, lease>>
    /\ UNCHANGED <<next, merged, count, recorded, history, updates, completed, lateWrite, total>>

Crash(d) ==
    /\ pc[d] = "running"
    /\ pc' = [pc EXCEPT ![d] = "dead"]
    /\ UNCHANGED <<next, merged, count, lease, result, recorded, history, updates, completed, lateWrite, total>>

LeaseExpires ==
    /\ lease # 0
    /\ LiveLeaseCanExpire \/ pc[lease] = "dead"
    /\ lease' = 0
    /\ UNCHANGED <<pc, next, merged, count, result, recorded, history, updates, completed, lateWrite, total>>

ClientUpdate(i) ==
    /\ updates < MaxUpdates /\ history[i] # <<>>
    /\ updates' = updates + 1
    /\ history' = [history EXCEPT ![i] = Append(@, "client")]
    /\ UNCHANGED <<pc, next, merged, count, lease, result, recorded, completed, lateWrite, total>>

Complete ==
    /\ ~completed /\ result # 0
    /\ completed' = TRUE
    /\ total' = count[result]
    /\ UNCHANGED <<pc, next, merged, count, lease, result, recorded, history, updates, lateWrite>>

Next ==
    \/ \E d \in Deliveries :
        \/ Deliver(d) \/ Commit(d) \/ Return(d) \/ Crash(d)
        \/ \E size \in 1..BatchSize : Merge(d, size)
    \/ LeaseExpires
    \/ \E i \in Ids : ClientUpdate(i)
    \/ Complete

Spec == Init /\ [][Next]_vars

ResourcesOf(l) == {i \in Ids : i[1] = l /\ history[i] # <<>>}
ImportsOf(i) == Cardinality({v \in DOMAIN history[i] : history[i][v] = "import"})

NothingMissing == completed => \A l \in Lines : ResourcesOf(l) # {}
OneResourcePerLine == completed => \A l \in Lines : Cardinality(ResourcesOf(l)) <= 1
OneVersionPerLine == completed => \A i \in Ids : ImportsOf(i) <= 1
UpdateSurvives == completed => \A i \in Ids :
    (\E v \in DOMAIN history[i] : history[i][v] = "client") => history[i][Len(history[i])] = "client"
CountIsLines == completed => total = N

\* Reachability probes: each must be violated, or the cases above prove nothing.
NeverCompletesAfterRedelivery == ~(completed /\ result = MaxDeliveries)
NeverWritesAfterCompletion == ~lateWrite
=============================================================================
