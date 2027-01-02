------------------------- MODULE SearchDuringUpdate -------------------------
(* One resource, updated MaxUpdates times while one search runs. Every version matches every criterion.
   A row's key is its version: MergeResources gives each version a higher surrogate id than the last.
   SKILL.md maps each action to its source. *)
EXTENDS Integers, FiniteSets

CONSTANTS Criteria,             \* search tables the query reads: a subset of {"Token", "String"}
          MaxUpdates,
          RowVersions,          \* FALSE: locking READ COMMITTED. TRUE: READ_COMMITTED_SNAPSHOT
          MergeIsAtomic,        \* TRUE is the code
          FetchIgnoresHistory   \* TRUE is the code

Versions == 1..(MaxUpdates + 1)
Tables == {"Resource", "Token", "String"}

\* The statements of MergeResources that touch these tables, in order.
Script == << [do |-> "retire", table |-> "Resource"], [do |-> "retire", table |-> "Token"],
             [do |-> "retire", table |-> "String"],
             [do |-> "insert", table |-> "Resource"], [do |-> "insert", table |-> "Token"],
             [do |-> "insert", table |-> "String"], [do |-> "commit", table |-> "Resource"] >>

VARIABLES
    rows,       \* table -> versions present; for Resource, versions with IsHistory = 0. Includes uncommitted writes
    committed,  \* the same, as of the last commit
    locked,     \* table -> versions on which the update holds an exclusive lock
    new, step,  \* version being written, and position in Script
    phase,      \* search: "idle", "match", "fetch", "done"
    snapshot,   \* what the match statement reads when RowVersions
    cursor,     \* table -> last key read
    seen,       \* table -> versions read
    result      \* versions returned

vars == <<rows, committed, locked, new, step, phase, snapshot, cursor, seen, result>>
writer == <<rows, committed, locked, new, step>>
search == <<phase, snapshot, cursor, seen, result>>

Init ==
    /\ rows = [t \in Tables |-> {1}] /\ committed = rows
    /\ locked = [t \in Tables |-> {}]
    /\ new = 2 /\ step = 1
    /\ phase = "idle" /\ snapshot = rows
    /\ cursor = [t \in Criteria |-> 0] /\ seen = [t \in Criteria |-> {}] /\ result = {}

----------------------------------------------------------------------------
Statement ==
    LET s == Script[step] IN
    /\ new \in Versions /\ s.do # "commit"
    /\ rows' = [rows EXCEPT ![s.table] = IF s.do = "retire" THEN @ \ {new - 1} ELSE @ \cup {new}]
    /\ IF ~MergeIsAtomic /\ s.do = "retire" /\ s.table = "Token"
       THEN committed' = rows' /\ locked' = [t \in Tables |-> {}]
       ELSE /\ UNCHANGED committed
            /\ locked' = [locked EXCEPT ![s.table] = @ \cup {IF s.do = "retire" THEN new - 1 ELSE new}]
    /\ step' = step + 1
    /\ UNCHANGED <<new, search>>

Commit ==
    /\ new \in Versions /\ Script[step].do = "commit"
    /\ committed' = rows /\ locked' = [t \in Tables |-> {}]
    /\ new' = new + 1 /\ step' = 1
    /\ UNCHANGED <<rows, search>>

----------------------------------------------------------------------------
StartMatch ==
    /\ phase = "idle" /\ phase' = "match" /\ snapshot' = committed
    /\ UNCHANGED <<writer, cursor, seen, result>>

\* Keys the scan still has to visit. A deleted row keeps its lock until commit, so the scan stops at it too.
Ahead(t) == {v \in (IF RowVersions THEN snapshot[t] ELSE rows[t] \cup locked[t]) : v > cursor[t]}
NextKey(t) == CHOOSE v \in Ahead(t) : \A u \in Ahead(t) : v <= u

\* Read the next index row of one table, in key order. Tables may interleave in any way: that is the join plan.
ReadIndexRow(t) ==
    /\ phase = "match" /\ Ahead(t) # {}
    /\ RowVersions \/ NextKey(t) \notin locked[t]
    /\ seen' = [seen EXCEPT ![t] = @ \cup {NextKey(t)}]
    /\ cursor' = [cursor EXCEPT ![t] = NextKey(t)]
    /\ UNCHANGED <<writer, phase, snapshot, result>>

\* The scan reached the end of one table. Rows inserted there later are not read.
EndTable(t) ==
    /\ phase = "match" /\ cursor[t] <= MaxUpdates + 1 /\ Ahead(t) = {}
    /\ cursor' = [cursor EXCEPT ![t] = MaxUpdates + 2]
    /\ UNCHANGED <<writer, phase, snapshot, seen, result>>

EndMatch ==
    /\ phase = "match" /\ \A t \in Criteria : cursor[t] = MaxUpdates + 2
    /\ phase' = "fetch"
    /\ UNCHANGED <<writer, snapshot, cursor, seen, result>>

Matched == {v \in Versions : \A t \in Criteria : v \in seen[t]}

\* The second statement: read the matched dbo.Resource rows by key. History rows are kept, so every key resolves.
Fetch ==
    /\ phase = "fetch"
    /\ RowVersions \/ Matched \cap locked["Resource"] = {}
    /\ result' = IF FetchIgnoresHistory THEN Matched ELSE Matched \cap committed["Resource"]
    /\ phase' = "done"
    /\ UNCHANGED <<writer, snapshot, cursor, seen>>

Next == Statement \/ Commit \/ StartMatch \/ EndMatch \/ Fetch
        \/ \E t \in Criteria : ReadIndexRow(t) \/ EndTable(t)
Spec == Init /\ [][Next]_vars

----------------------------------------------------------------------------
NeverOmitted == phase = "done" => result # {}
NeverTwice == phase = "done" => Cardinality(result) <= 1

\* Expected to be violated: the model does reach a search that returns a version committed while it ran.
ReachNewVersion == ~(phase = "done" /\ result = {MaxUpdates + 1} /\ snapshot["Resource"] = {1})
=============================================================================
