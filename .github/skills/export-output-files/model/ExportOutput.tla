---------------------------- MODULE ExportOutput ----------------------------
(* One $export job: deliveries of ExportWorkerActivity for fixed partitions, the output files they append to,  *)
(* and the manifest the job completes with. The partitions come from durable orchestration history, so every   *)
(* delivery of a partition gets the same input. SKILL.md maps each action to the code.                         *)
EXTENDS Naturals

CONSTANTS
    Partitions,
    Chunks,               \* AppendBlobAsync calls a partition needs
    MaxDeliveries,        \* times one partition's task can be handed to a worker
    Output,               \* "append": the code. "truncate": empty the file first. "own-file": one file per delivery
    LiveLeaseCanExpire,   \* a paused worker can lose its task and still resume
    WaitForAllWorkers,    \* the orchestration awaits every worker before completing the job
    AppendBeforeResult    \* a worker returns only after its last append

VARIABLES
    pc,         \* [partition][delivery]: "none", "opened", "writing", "done", "dead"
    written,    \* [partition][delivery]: chunks this delivery has appended
    lease,      \* [partition]: the delivery that holds the task, 0 if none
    result,     \* [partition]: the delivery whose result is in history, 0 if none
    file,       \* [partition][file name][chunk]: copies in the file
    completed,  \* the job is Completed
    lateAppend,
    manifest    \* [partition]: the delivery the published entry came from, 0 if not listed

vars == <<pc, written, lease, result, file, completed, lateAppend, manifest>>
Deliveries == 1..MaxDeliveries
Name(d) == IF Output = "own-file" THEN d ELSE 0
Empty == [c \in 1..Chunks |-> 0]

Init ==
    /\ pc = [p \in Partitions |-> [d \in Deliveries |-> "none"]]
    /\ written = [p \in Partitions |-> [d \in Deliveries |-> 0]]
    /\ lease = [p \in Partitions |-> 0]
    /\ result = [p \in Partitions |-> 0]
    /\ file = [p \in Partitions |-> [n \in 0..MaxDeliveries |-> Empty]]
    /\ completed = FALSE
    /\ lateAppend = FALSE
    /\ manifest = [p \in Partitions |-> 0]

Deliver(p, d) ==
    /\ result[p] = 0 /\ lease[p] = 0
    /\ pc[p][d] = "none" /\ \A e \in 1..(d - 1) : pc[p][e] # "none"
    /\ pc' = [pc EXCEPT ![p][d] = "opened"]
    /\ lease' = [lease EXCEPT ![p] = d]
    /\ UNCHANGED <<written, result, file, completed, lateAppend, manifest>>

Open(p, d) ==
    /\ pc[p][d] = "opened"
    /\ pc' = [pc EXCEPT ![p][d] = "writing"]
    /\ file' = IF Output = "truncate" THEN [file EXCEPT ![p][0] = Empty] ELSE file
    /\ UNCHANGED <<written, lease, result, completed, lateAppend, manifest>>

Append(p, d) ==
    /\ pc[p][d] = "writing" /\ written[p][d] < Chunks
    /\ written' = [written EXCEPT ![p][d] = @ + 1]
    /\ lateAppend' = (lateAppend \/ completed)
    /\ file' = [file EXCEPT ![p][Name(d)][written[p][d] + 1] = @ + 1]
    /\ UNCHANGED <<pc, lease, result, completed, manifest>>

\* The first result deletes the task and enters history. A later one is refused, but its appends stay.
Return(p, d) ==
    /\ pc[p][d] = "writing"
    /\ written[p][d] = Chunks \/ (~AppendBeforeResult /\ written[p][d] = Chunks - 1)
    /\ pc' = [pc EXCEPT ![p][d] = "done"]
    /\ IF result[p] = 0
       THEN result' = [result EXCEPT ![p] = d] /\ lease' = [lease EXCEPT ![p] = 0]
       ELSE UNCHANGED <<result, lease>>
    /\ UNCHANGED <<written, file, completed, lateAppend, manifest>>

Crash(p, d) ==
    /\ pc[p][d] \in {"opened", "writing"}
    /\ pc' = [pc EXCEPT ![p][d] = "dead"]
    /\ UNCHANGED <<written, lease, result, file, completed, lateAppend, manifest>>

LeaseExpires(p) ==
    /\ lease[p] # 0
    /\ LiveLeaseCanExpire \/ pc[p][lease[p]] = "dead"
    /\ lease' = [lease EXCEPT ![p] = 0]
    /\ UNCHANGED <<pc, written, result, file, completed, lateAppend, manifest>>

Complete ==
    /\ ~completed
    /\ WaitForAllWorkers => \A p \in Partitions : result[p] # 0
    /\ completed' = TRUE
    /\ manifest' = result
    /\ UNCHANGED <<pc, written, lease, result, file, lateAppend>>

Next ==
    \/ \E p \in Partitions, d \in Deliveries :
        Deliver(p, d) \/ Open(p, d) \/ Append(p, d) \/ Return(p, d) \/ Crash(p, d)
    \/ \E p \in Partitions : LeaseExpires(p)
    \/ Complete

Spec == Init /\ [][Next]_vars

Published(p) == file[p][Name(manifest[p])]
NothingMissing == completed => \A p \in Partitions : manifest[p] # 0 /\ \A c \in 1..Chunks : Published(p)[c] >= 1
NothingRepeated == completed => \A p \in Partitions : manifest[p] # 0 => \A c \in 1..Chunks : Published(p)[c] <= 1

\* Reachability probes: each must be violated, or the cases above prove nothing.
NeverCompletesAfterRedelivery == ~(completed /\ \E p \in Partitions : manifest[p] = MaxDeliveries)
NeverWritesAfterCompletion == ~lateAppend
=============================================================================
