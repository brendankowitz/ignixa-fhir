--------------------------- MODULE ReindexCutoff ---------------------------
(* One tenant, one search parameter, one affected resource type. Every action is one SQL batch or one event
   append in the code; SKILL.md maps each to its source. A definitions position is the number of the
   activation it includes, so "indexed under definitions >= the activation" is row.defs >= act. *)
EXTENDS Integers, FiniteSets

CONSTANTS Writers, Resources, MaxAct, MaxJobs,
          CompletedRefusesMerge,  \* FALSE is the code: MergeResources commits rows for a completed transaction
          AllocationChecksBarrier, BarrierBeforeCutoff, DrainBeforeScan, FencedIndexWrite,
          FailedRangeBlocksEnable, FinishChecksOwner

\* Surrogate ids 0..FirstId-1 belong to rows that predate the run; each writer then allocates one transaction.
FirstId == Cardinality(Resources)
Ids == FirstId..(FirstId + Cardinality(Writers) - 1)
Jobs == 1..MaxJobs
None == [sur |-> -1, defs |-> -1]
NoRead == [res |-> "none", sur |-> -1, defs |-> -1]

VARIABLES
    act, status, owner,             \* conformance projection of the parameter
    rows,                           \* current row per resource: surrogate id, definitions it was indexed under
    nextId, inserted, completed,    \* dbo.Transactions
    barrier,                        \* dbo.Parameters MinAcceptedDefinitionsEventId
    w,                              \* writers
    job                             \* reindex jobs

vars == <<act, status, owner, rows, nextId, inserted, completed, barrier, w, job>>
params == <<act, status, owner>>
txs == <<nextId, inserted, completed>>

Max(S) == IF S = {} THEN -1 ELSE CHOOSE x \in S : \A y \in S : x >= y
Exists(r) == rows[r].sur >= 0

Init ==
    /\ act = 1 /\ status = "Pending" /\ owner = 0
    /\ rows \in [Resources -> {None} \cup [sur : 0..(FirstId - 1), defs : {0}]]
    /\ \A r, q \in Resources : r # q /\ Exists(r) => rows[r].sur # rows[q].sur
    /\ nextId = FirstId /\ inserted = {} /\ completed = {}
    /\ barrier = 0
    /\ w = [x \in Writers |-> [pc |-> "idle", res |-> "none", defs |-> -1, base |-> -1, id |-> 0]]
    /\ job = [j \in Jobs |-> [pc |-> "none", target |-> 0, b |-> -1, s |-> -1, cursor |-> -1,
                              read |-> NoRead, failed |-> FALSE, closed |-> FALSE]]

----------------------------------------------------------------------------
(* Resource writers. The instance may be behind, so its definitions are any position up to act. *)
Extract(x) == \E r \in Resources, d \in 0..act :
    /\ w[x].pc = "idle"
    /\ w' = [w EXCEPT ![x] = [pc |-> "extracted", res |-> r, defs |-> d, base |-> rows[r].sur, id |-> 0]]
    /\ UNCHANGED <<params, rows, txs, barrier, job>>

\* The id is drawn before the row is inserted, so ids can be inserted out of order (issue 487).
DrawId(x) ==
    /\ w[x].pc = "extracted"
    /\ w' = [w EXCEPT ![x].pc = "drawn", ![x].id = nextId]
    /\ nextId' = nextId + 1
    /\ UNCHANGED <<params, rows, inserted, completed, barrier, job>>

InsertTransaction(x) ==
    /\ w[x].pc = "drawn"
    /\ inserted' = inserted \cup {w[x].id}
    /\ w' = [w EXCEPT ![x].pc = "allocated"]
    /\ UNCHANGED <<params, rows, nextId, completed, barrier, job>>

CheckBarrier(x) ==
    /\ w[x].pc = "allocated"
    /\ IF AllocationChecksBarrier /\ w[x].defs < barrier
       THEN /\ completed' = completed \cup {w[x].id}
            /\ w' = [w EXCEPT ![x].pc = "done"]
       ELSE /\ w' = [w EXCEPT ![x].pc = "accepted"]
            /\ UNCHANGED completed
    /\ UNCHANGED <<params, rows, nextId, inserted, barrier, job>>

\* MergeResources: rows and IsCompleted commit together. A superseded base version is a conflict.
Merge(x) ==
    /\ w[x].pc = "accepted"
    /\ LET refused == CompletedRefusesMerge /\ w[x].id \in completed
           conflict == rows[w[x].res].sur # w[x].base
       IN rows' = IF refused \/ conflict THEN rows
                  ELSE [rows EXCEPT ![w[x].res] = [sur |-> w[x].id, defs |-> w[x].defs]]
    /\ completed' = completed \cup {w[x].id}
    /\ w' = [w EXCEPT ![x].pc = "done"]
    /\ UNCHANGED <<params, nextId, inserted, barrier, job>>

\* TransactionWatcherActivity: any incomplete transaction whose heartbeat is old. Nothing renews a heartbeat,
\* so a live writer that is merely slow qualifies.
WatcherCompletes(i) ==
    /\ i \in inserted \ completed
    /\ completed' = completed \cup {i}
    /\ UNCHANGED <<params, rows, nextId, inserted, barrier, w, job>>

----------------------------------------------------------------------------
(* The parameter and its reindex jobs. *)
Redefine ==
    /\ act < MaxAct
    /\ act' = act + 1 /\ status' = "Pending" /\ owner' = 0
    /\ UNCHANGED <<rows, txs, barrier, w, job>>

StartJob(j) ==
    /\ job[j].pc = "none"
    /\ \A k \in Jobs : k < j => job[k].closed
    /\ status = "Pending"
    /\ status' = "Reindexing" /\ owner' = j
    /\ job' = [job EXCEPT ![j].pc = "raise", ![j].target = act]
    /\ UNCHANGED <<act, rows, txs, barrier, w>>

RaiseTo(j) == barrier' = IF barrier < job[j].target THEN job[j].target ELSE barrier
WithCutoff(j, pc) ==
    [job EXCEPT ![j].pc = pc, ![j].b = Max(inserted),
                ![j].s = Max(inserted \cup {rows[r].sur : r \in Resources})]

\* RaiseBarrierAsync: the raise and the cutoff read are separate statements.
Raise1(j) ==
    /\ job[j].pc = "raise"
    /\ IF BarrierBeforeCutoff
       THEN RaiseTo(j) /\ job' = [job EXCEPT ![j].pc = "cutoff"]
       ELSE UNCHANGED barrier /\ job' = WithCutoff(j, "cutoff")
    /\ UNCHANGED <<params, rows, txs, w>>

Raise2(j) ==
    /\ job[j].pc = "cutoff"
    /\ IF BarrierBeforeCutoff
       THEN UNCHANGED barrier /\ job' = WithCutoff(j, "drain")
       ELSE RaiseTo(j) /\ job' = [job EXCEPT ![j].pc = "drain"]
    /\ UNCHANGED <<params, rows, txs, w>>

Drain(j) ==
    /\ job[j].pc = "drain"
    /\ DrainBeforeScan => \A i \in inserted \ completed : i > job[j].b
    /\ job' = [job EXCEPT ![j].pc = "scan"]
    /\ UNCHANGED <<params, rows, txs, barrier, w>>

InRange(j) == {r \in Resources : Exists(r) /\ rows[r].sur > job[j].cursor /\ rows[r].sur <= job[j].s}

\* The worker extracts under any definitions at or after its target.
ReadRow(j) ==
    /\ job[j].pc = "scan" /\ job[j].read = NoRead
    /\ \E r \in InRange(j), d \in job[j].target..act :
        /\ \A q \in InRange(j) : rows[r].sur <= rows[q].sur
        /\ job' = [job EXCEPT ![j].read = [res |-> r, sur |-> rows[r].sur, defs |-> d]]
    /\ UNCHANGED <<params, rows, txs, barrier, w>>

\* Allowed in every phase: a job that was cancelled or gave up can leave its activity running.
WriteIndex(j) ==
    LET read == job[j].read
        refused == FencedIndexWrite /\ barrier > read.defs
    IN  /\ read # NoRead
        /\ rows' = IF refused \/ rows[read.res].sur # read.sur THEN rows
                   ELSE [rows EXCEPT ![read.res].defs = read.defs]
        /\ job' = [job EXCEPT ![j].read = NoRead,
                              ![j].cursor = IF refused THEN -1 ELSE read.sur]
        /\ UNCHANGED <<params, txs, barrier, w>>

\* At-least-once activity delivery: the range is scanned again.
RetryRange(j) ==
    /\ job[j].pc = "scan" /\ job[j].cursor >= 0 /\ job[j].read = NoRead
    /\ job' = [job EXCEPT ![j].cursor = -1]
    /\ UNCHANGED <<params, rows, txs, barrier, w>>

FinishScan(j) ==
    /\ job[j].pc = "scan" /\ job[j].read = NoRead /\ InRange(j) = {}
    /\ job' = [job EXCEPT ![j].pc = "complete"]
    /\ UNCHANGED <<params, rows, txs, barrier, w>>

\* Drain timeout, extraction failure or exhausted range retries.
GiveUp(j) ==
    /\ job[j].pc \in {"drain", "scan"}
    /\ job' = [job EXCEPT ![j].pc = "complete", ![j].failed = TRUE]
    /\ UNCHANGED <<params, rows, txs, barrier, w>>

Owns(j) == status = "Reindexing" /\ owner = j /\ job[j].target = act

\* CompleteReindexActivity appends the outcome before it writes the terminal status, so it can run twice.
AppendOutcome(j) ==
    /\ job[j].pc = "complete" /\ ~job[j].closed
    /\ IF Owns(j) \/ ~FinishChecksOwner
       THEN /\ status' = IF job[j].failed /\ FailedRangeBlocksEnable THEN "Pending" ELSE "Enabled"
            /\ owner' = 0
       ELSE UNCHANGED <<status, owner>>
    /\ UNCHANGED <<act, rows, txs, barrier, w, job>>

\* The terminal status write; it follows an outcome append, or a cancel or reconcile that fails owned targets.
Close(j) ==
    /\ job[j].pc # "none" /\ ~job[j].closed
    /\ IF Owns(j) THEN status' = "Pending" /\ owner' = 0 ELSE UNCHANGED <<status, owner>>
    /\ job' = [job EXCEPT ![j].closed = TRUE]
    /\ UNCHANGED <<act, rows, txs, barrier, w>>

Next ==
    \/ \E x \in Writers : Extract(x) \/ DrawId(x) \/ InsertTransaction(x) \/ CheckBarrier(x) \/ Merge(x)
    \/ \E i \in Ids : WatcherCompletes(i)
    \/ Redefine
    \/ \E j \in Jobs : \/ StartJob(j) \/ Raise1(j) \/ Raise2(j) \/ Drain(j) \/ ReadRow(j) \/ WriteIndex(j)
                       \/ RetryRange(j) \/ FinishScan(j) \/ GiveUp(j) \/ AppendOutcome(j) \/ Close(j)

Spec == Init /\ [][Next]_vars

----------------------------------------------------------------------------
\* The property (spec F2, section 9.1).
EnabledMeansIndexed == status = "Enabled" => \A r \in Resources : Exists(r) => rows[r].defs >= act

\* Reachability witnesses: each must be VIOLATED, or the property above holds only because nothing happens.
NeverEnablesAfterDrainedStaleWrite ==
    ~(status = "Enabled" /\ \E x \in Writers : /\ w[x].pc = "done" /\ w[x].defs < act
                                              /\ rows[w[x].res].sur = w[x].id)
NeverEnablesSecondActivation == ~(status = "Enabled" /\ act = 2 /\ job[2].closed /\ ~job[2].failed)
NeverRefusesStaleAllocation ==
    ~(status = "Enabled" /\ \E x \in Writers : w[x].pc = "done" /\ w[x].defs < act /\ w[x].id \in completed
                                              /\ rows[w[x].res].sur < w[x].id)
============================================================================
