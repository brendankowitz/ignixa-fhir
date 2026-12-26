# Sources of the default acute-care model

`default-model.json` is authored. Five kinds of value or structure relate to the reference corpus, and every number
among them is a rounded headline aggregate (one or two significant figures); no row-level value, identifier, code, text
or fine distribution of it is shipped:

1. **Per-kind volume and size calibration targets** the volumes are tuned to reproduce (seed 42, 500 patients, full
   density): about 9,300 resources and 8.3 MB of raw NDJSON per patient, 72% of resources charted ICU observations and
   12% lab observations. `DefaultModelCalibrationTests` pins them (±5% resources, ±10% bytes, ±0.02 shares).
2. **Chain shares the model carries directly**: `chains.requestToDispense.share` 0.81,
   `chains.requestToAdministration.share` 0.39 and `chains.organismToSusceptibility.share` 0.35 (about 65% of organisms
   have no susceptibility).
3. **Measured fault rates**: `MissingUnit`, `DroppedOptionalLink`, `ExactDuplicate` and `DuplicateIdentifier` (see
   `messiness` below); every other fault rate is an authored placeholder.
4. **Systematic-quirk presence shares**: every hospital stay's last location ends after the stay, 0.99 of ED visits end
   before admission, and hospital procedure times are padded to local midnight (see `quirks` below); the magnitudes are
   authored.
5. **Element shapes**: which elements and references each resource kind carries (structure only), which an optional
   local developer tool compares with it; the structures follow FHIR R4 and US Core, and every value and every presence
   share in them is authored with the reference or rationale its row states, none measured (see "Patient and
   encounter shapes", "Medication shapes" and "Observation, microbiology and procedure shapes" below).

Everything else (every distribution, quantile knot, catalog entry, unit, reference range, weight, correlation and
per-bin count shape) is independently authored: either from the specific public reference or stated rationale its row
cites, or, where a row says **authored (illustrative)**, as a plausible value chosen by hand with no reference behind its exact number.
Which codes a catalog holds is authored too, but each code's display is the defining terminology's own text (below),
not independently authored. None is estimated from row-level data, and no value is copied from any real dataset. A locally learned model (`ignixa-cohort learn`)
replaces these values with fitted ones on the user's own data and is never committed.

Codes and displays were checked against public terminology services: LOINC and SNOMED CT with
`CodeSystem/$lookup` on the HL7 terminology server `tx.fhir.org/r4` (displays verbatim, including LOINC tall-man
lettering such as `ceFAZolin`), ICD-10-CM through the NLM Clinical Table Search Service, ICD-10-PCS through
`tx.fhir.org`, RxNorm through the NLM RxNav REST API, and HL7 code systems from the FHIR R4 (4.0.1) CodeSystem resources.

## Document

| Section | Source |
|---|---|
| `modelVersion` | Model format version of this engine (schema `cohort-model.schema.json`). |
| `flavor` | The only flavor, `acute-care` (docs page `fhir-fakes-cohorts.md`). |
| `canonicals` | Neutral `http://ignixa.dev/fhir/cohort/...` profile, identifier-system and local code-system URLs, patchable as model data; no canonical of any published implementation guide. `localCodeSystem` is the system the `CodeSystemFallback` fault writes codes in. |
| `messiness` | Scale 1. Only four faults have a measured rate. A rate's target is the share of a kind's resources that shows the fault, and every target is one of two kinds. **Rounded headline aggregates of the reference corpus:** `MissingUnit` 0.058 on `LabObservation` and 0.14 on `IcuChartObservation` (the corpus's unit headline, lab 5.8% and chart 14%, read as results without a unit); `DroppedOptionalLink` 0.15 on `HospitalEncounter` (discharge disposition missing from 15% of hospital encounters); `ExactDuplicate` 0.0017 on `LabObservation` and 0.0029 on `IcuChartObservation` (the share of each kind's results that repeat an earlier result exactly); `DuplicateIdentifier` 0.00097 on both (the share of lab and charted results filed under another result's identifier). The corpus does not attribute duplicate identifiers to a kind, so spreading them evenly over lab and charted results is authored (illustrative). Each rate is a rate, rounded to two significant figures; no count is shipped. **Authored (illustrative) placeholders pending local measurement**, where the corpus shows a fault as present without a headline rate: 0.001 for `UnitVariant`, `SentinelValue`, `ImplausibleValue` and `FloatNoise` on lab and charted results (the kinds the evidence names), and 0.001 for `ReducedDatePrecision`, `TrailingWhitespace`, `PlaceholderText`, `FreeTextCode`, `CodeSystemFallback`, `CorrectedStatus` and `BoilerplateNarrative` on every kind the catalogue lists for them. **Competing faults:** where two faults compete for one field, the first in precedence wins and the other is not injected, so a model rate is its target divided by the chance that no earlier fault takes the field, rounded to two significant figures. That gives `UnitVariant` 0.001 / (1 − 0.058) = 0.0011 on lab and 0.001 / (1 − 0.14) = 0.0012 on chart. Every other competition (sentinel before implausible before float noise, a placeholder before the value faults, free text before a code-system fallback) moves a 0.001 target by less than the rounding. `GraphFaultTests` checks every rated fault against its target within binomial bounds. The fault forms are authored in code: sentinel `999999`; implausible readings at 10× the larger magnitude of an item's value distribution at its ends; one trailing space; `___` placeholders; a fixed table of unit spellings per UCUM unit, which changes a quantity's `unit` text and keeps its UCUM `code`; a generic narrative sentence (`ObservationTemplate.BoilerplateNarrativeDiv`); and a duplicate identifier's re-drawn value. |
| `fidelity` | `correlated` for labs and charting (docs page `fhir-fakes-cohorts.md`, "Fidelity tiers"), so a patient's values in one stay hold together by the authored `panels` and `baselines`. |
| `quirks` | Systematic quirks on, the flavor's documented default (docs page `fhir-fakes-cohorts.md`, "Systematic quirks"), each switchable and all switched off together by `enabled: false`. They are the engine's temporal model, not faults: no catalogue entry, ledger record or `messiness.scale` reaches them, and they add no resource. `lastLocationOverrun`: every hospital stay's last location ends after the stay; ED and ICU locations end with their encounter. Its presence on every hospital stay (100%) is a rounded headline aggregate of the reference corpus. The overrun's magnitude is authored (illustrative), not taken from the corpus: a documentation lag, the transfer recorded minutes after discharge and occasionally hours later, with quantile knots 0.02, 0.05, 0.1, 0.15, 0.2, 0.3, 0.5, 1 and 4 hours (median 12 minutes, maximum 4 hours; a constant in `EncountersProvider`, not a model value). `edEndsBeforeAdmission`: an ED visit ends before the hospital stay it leads to starts in 0.99 of visits (rounded headline aggregate of the reference corpus; a constant in `EncountersProvider`, not a model value) and at admission otherwise; the lead, uniform from one second to one hour and capped so the visit keeps at least one second (a visit of one second or less ends at admission), is authored (illustrative); the visit's events (triage, vital signs, ED dispenses, home-medication statements and ED procedures) stay within the visit as written. `midnightProcedureTimes`: hospital procedure times are date-padded to local midnight (`T00:00:00`) of their day, as in the reference corpus; ED and ICU procedures keep their drawn times (authored scope). |
| `support` | Free-form provenance summary of this document, and `support.verification`, the thresholds `verify` holds a sample to (below). |

## `support.verification`

Verification tolerance, authored: each is the floor `ignixa-cohort verify` allows a sample generated from this model,
`z` the standard errors of sampling it adds where the learner records a cell's patients or records. Override one with
`--set support.verification.<kind>=x`.

| Threshold | Value | Source |
|---|---|---|
| `support.verification.quantiles` | 0.05 | Verification tolerance, authored. KS-distance floor for a learned quantile table: the sketch's windowed knots and what the rounding tolerance leaves. |
| `support.verification.counts` | 0.1 | Verification tolerance, authored. Relative excess of a volume count percentile beyond its sampling band; a doubled lab density measures about 0.65 to 1 on a 200-patient sample. |
| `support.verification.shares` | 0.01 | Verification tolerance, authored. Share floor: four-decimal rounding of learned shares. |
| `support.verification.weights` | 0.05 | Verification tolerance, authored. Weight floor for categoricals and catalogs, covering the renormalization over suppressed codes. |
| `support.verification.distinctPickWeights` | 0.06 | Verification tolerance, authored. Weight floor for catalogs whose codes never repeat within a parent, whose picks within one parent are not independent. |
| `support.verification.correlation` | 0.05 | Verification tolerance, authored. Floor for a learned panel correlation element. |
| `support.verification.baselines` | 0.1 | Verification tolerance, authored. Floor for a learned between-patient share or lag-1. On clean samples of the default model at the correlated tier (200 patients at lab density 0.5, and 1,000 to 1,500 patients at lab density 0.1; 26 seeds), the worst error per sample, sampling included, was 0.06 to 0.17 for the share and 0.05 to 0.11 for lag-1. |
| `support.verification.faultRates` | 0.0005 | Verification tolerance, authored. Floor for a catalogued fault's learned rate on a kind against `min(1, scale × rate)`: the learner counts each fault over the records that could show it, the engine's injection probability, so only six-decimal rounding and slack remain beside the binomial allowance over the fault's trials. Messiness the learner cannot classify is reported as a warning, never a failure. |
| `support.verification.z` | 3 | Verification tolerance, authored. Standard errors of sampling added to each floor over the exact patients or records `support.<section>.cells` records for the cell. |
| `support.verification.unresolvedReferences` | 0 | Verification tolerance, authored. A clean run resolves every reference on every path. |
| `support.verification.unclassifiedRecords` | 0 | Verification tolerance, authored. A clean run holds only catalogued kinds. |
| `support.verification.r4Errors` | 0 | Verification tolerance, authored. A clean run is valid R4: no error or fatal issue among the sampled resources of any kind. |

## `population`

| Value | Source |
|---|---|
| `birthYear` 2062–2106 | The flavor's far-future date anchor (docs page `fhir-fakes-cohorts.md`, "Output format"), so no output can be mistaken for a real record; spread uniformly-ish across the window. |
| `ageAtFirstAdmission` | Adult age mix at the first admission, median 60 and range 18–95: US adult ICU admissions have a median age of 65 (IQR 53–75; Moin et al., JAMA 2025), and a first admission precedes later ones. |
| `gender` 0.55 male | 55.3% of 3.45 million US adult ICU admissions 2014–2023 were male (Moin E, et al. Use of life support and outcomes among patients admitted to intensive care units. JAMA 2025; doi:10.1001/jama.2025.2163); men are 57–70% of Swedish national ICU cohorts (Hägglöf E. Sex and gender aspects of critical illness. Doctoral thesis, Karolinska Institutet, 2026). |
| `deceasedShare` 0.10 | In-hospital mortality of US adult ICU admissions was 10.9% (Moin et al., JAMA 2025); SCCM "Critical Care Statistics" gives 10–29% for adult ICUs. A patient dies at most once, at the last discharge. |

## `timeline`

| Value | Source |
|---|---|
| `timeZone` | The engine's owned US Eastern rule (ADR 2611, "Owned time"). |
| `interAdmissionGapDays` | Shaped around published readmission rates: about 20% of Medicare patients are readmitted within 30 days and about a third within 90 days (Jencks, Williams and Coleman, N Engl J Med 2009;360:1418–28); 22% of this cohort's gaps fall within 30 days and 42% within 90. |
| `edToAdmissionHours` | Median 6.5 hours, somewhat above the 4–6 hours typical nationally of the CMS Hospital Inpatient Quality Reporting measure ED-1 (median time from ED arrival to ED departure for admitted patients). The median and the spread around it are authored (illustrative). |

## `topology`

| Value | Source |
|---|---|
| `staysPerPatient` | Authored (illustrative) multi-admission cohort: about 44% of patients have one stay, the mean is about 2.6 and the tail reaches 12, in line with frequent readmission of chronically ill patients (Jencks et al. 2009). Sized so that the run totals above are reproduced. |
| `losDays` | Median about 4 days, mean about 7, tail to 40: HCUP Statistical Brief #277 (2018 National Inpatient Sample) reports mean stays of about 4.5–5 days overall and about 7 days for septicemia, the most frequent principal diagnosis; the cohort is ICU-enriched. |
| `losBins` | Authored (illustrative) bins short (< 2 days), medium (2–7 days) and long (≥ 7 days). |
| `edShare` 0.6 | Emergency departments are the source of about half of US hospital admissions and most unplanned ones (Schuur and Venkatesh, N Engl J Med 2012;367:391–3); ICU-enriched cohorts arrive through the ED more often. |
| `icuShare` 0.6 | Authored (illustrative) ICU-enriched cohort. US-wide, ICU days are about 16.5% of hospital days (SCCM Critical Care Statistics); this cohort, like a critical-care research extract, has an ICU segment in 60% of its stays (about three quarters of patients have one), which the headline chart share (72% of resources) requires at a plausible charting rate. |
| `icuLosDays` | Median about 2.9 days, interquartile range about 1.6–5.3 and tail to 30: a 54-health-system US cohort of adult ICU admissions 2014–2023 (Moin E, et al. Use of life support and outcomes among patients admitted to intensive care units. JAMA 2025; doi:10.1001/jama.2025.2163) reports a median ICU stay of 2.1 days (IQR 1.1–4.2); the cohort is tilted towards longer stays. The engine caps an ICU stay at its hospital stay. |
| `patientsPerFacility` | Authored (illustrative): one facility per 5,000 patients, a mid-sized hospital's critical-care population. |
| `units` | Unit names authored (illustrative); roles and physical types from HL7 v3-RoleCode (HU, ICU, ER) and `location-physical-type` (`wa`, ward). |
| `admitSource` | Codes from HL7 `admit-source` (FHIR R4). Weights authored (illustrative): most non-ED admissions are physician referrals or transfers. |
| `dischargeDisposition` | Codes from HL7 `discharge-disposition` (FHIR R4). Weights authored (illustrative) in the order HCUP National Inpatient Sample discharge-status statistics report: most patients go home, then skilled nursing and rehabilitation. |

### Patient and encounter shapes

The patient and encounter kinds carry the Patient and Encounter elements of US Core (STU 3.1.1, on FHIR R4) and the FHIR
R4 base resources (engine version 5). Their codes, displays, presence shares and weights are constants in
`DemographicsProvider` and `EncountersProvider`, not model values; every share and weight is authored, either from the
public reference its row cites or, where it says so, **authored (illustrative)**. Displays are the code systems' own
text, checked as above (the CDC Race and Ethnicity codes, BCP 47 and HL7 v2 table 0069 included).

| Element | Source |
|---|---|
| Patient `name` | One `official` name whose `family` is the token `Synthetic-` followed by the medical record number, unique per patient: authored, so no generated patient bears a personal name (US Core Patient requires a name). |
| `us-core-race` | The US Core race extension: one `ombCategory` coding of the CDC Race and Ethnicity code system (`urn:oid:2.16.840.1.113883.6.238`) and a `text` repeating its display. Recorded for 0.9 of patients, authored (illustrative): self-reported race is often missing from hospital records. Weights 0.76 White, 0.15 Black or African American, 0.07 Asian, 0.015 American Indian or Alaska Native and 0.005 Native Hawaiian or Other Pacific Islander: the 2020 US Census race-alone shares (61.6%, 12.4%, 6.0%, 1.1% and 0.2%) renormalised over these five OMB categories and rounded. Patients reporting another race or more than one are among those without the extension (an authored simplification). |
| `us-core-ethnicity` | The US Core ethnicity extension, shaped like race. Recorded for 0.9 of patients, authored (illustrative). Weights 0.19 Hispanic or Latino and 0.81 Not Hispanic or Latino: the 2020 US Census Hispanic or Latino share (18.7%), rounded. |
| `us-core-birthsex` | The US Core birth sex extension (`valueCode` from the US Core Birth Sex value set: `F`, `M`, `UNK`), always recorded and taken to match administrative gender (`female` F, `male` M, otherwise UNK): an authored simplification. |
| `maritalStatus` | HL7 v3 `MaritalStatus` (`M`, `S`, `D`, `W`, `L`). Recorded for 0.95 of patients, authored (illustrative). Weights 0.48 married, 0.29 never married, 0.11 divorced, 0.10 widowed and 0.02 legally separated: authored (illustrative) around the US Census Bureau American Community Survey's marital status of adults (about 48% married, 34% never married, 11% divorced, 6% widowed and 2% separated), tilted towards widowed for an older inpatient population. |
| `communication.language` | BCP 47 language tags (`urn:ietf:bcp:47`; US Core's language value set). Recorded for 0.95 of patients, authored (illustrative). Weights 0.85 English, 0.11 Spanish, 0.02 Chinese, 0.01 Vietnamese and 0.01 Arabic: authored (illustrative) around the American Community Survey's languages spoken at home (English only about 78%, Spanish about 13%, Chinese, Vietnamese and Arabic among the next most common), with most bilingual patients preferring English for care. |
| Encounter `identifier` | `use` `usual` and an `assigner` naming the facility Organization (FHIR R4 Identifier), on every encounter: authored. |
| `class` | The v3-ActCode `display` of each class code (`inpatient encounter`, `emergency`, `inpatient acute`). |
| `type` | SNOMED CT, one per encounter (US Core Encounter requires a type; FHIR R4 binds it by example): 4525004 Emergency department patient visit (a patient encounter procedure, 308335008, as in the US Core Encounter Type value set) for ED visits, and the admission procedures (305056002) 305351004 Admission to intensive care unit for ICU stays and, for hospital stays, 183452005 Emergency hospital admission when the stay arrives through the ED, 8715000 Hospital admission, elective for an elective admission and 32485007 Hospital admission otherwise. The four admission and ICU codes lie outside the US Core Encounter Type value set, whose codes are patient encounter procedures (308335008); US Core binds `type` extensibly, so they are used because no code of the set means an admission or an ICU stay. |
| `priority` | HL7 v3 `ActPriority`, hospital stays only: `EM` emergency for a stay arriving through the ED; any other is `EL` elective at 0.6, else `UR` urgent, authored (illustrative). |
| `serviceType` | HL7 v2 table 0069 Hospital Service (`http://terminology.hl7.org/CodeSystem/v2-0069`), the target of PV1-10 in the HL7 v2-to-FHIR mapping, hospital stays only: its suggested values with weights 0.6 `MED`, 0.25 `SUR`, 0.1 `CAR`, 0.04 `PUL` and 0.01 `URO`, authored (illustrative), medicine dominating an ICU-enriched cohort. |
| ED `hospitalization.admitSource` | Where an ED patient came from, in HL7 `admit-source` (FHIR R4), written while `topology.admitSource` is set. Weights 0.7 `other`, 0.1 `gp`, 0.08 `nursing`, 0.07 `hosp-trans` and 0.05 `mp`, authored (illustrative): most ED patients present themselves or arrive by ambulance from home, which the code system has no code for. An ED visit has no discharge disposition: every visit leads to the hospital stay it is part of, and the code system has no code for an admission to the same hospital. |

## `volumes`

Every count knot is reproducible from this section; `DefaultModelCalibrationTests` recomputes the rate-based ones from
the two tables below and fails if `default-model.json` drifts from them.

**Rate-based groups.** Knot *i* of bin *b* is `base + rate × days[b][i]`, rounded half up to two significant figures.
Hospital groups use the hospital stay's bin, ICU groups the ICU segment's bin (`IcuEnd − IcuStart`), both with the
`topology.losBins` bounds. `days` are authored (illustrative) typical lengths, in days, at the bin's quantiles 0, 1/6, …, 1:

| Bin | Days |
|---|---|
| short | 0.1, 0.4, 0.7, 1, 1.3, 1.6, 2 |
| medium | 2, 2.5, 3, 3.5, 4.5, 5.5, 7 |
| long | 7, 8, 10, 12, 15, 20, 40 |

| Group | Bins | Base | Rate (per day) | Source of the rate |
|---|---|---|---|---|
| `volumes.chart` | ICU | 0 | 120 | Charting rounds per ICU day, each charting every `items.chart` entry (11), so about 1,300 documented items per ICU day. The published median is 1,348 items per patient-day (IQR 1,018–1,664) in a **paediatric** ICU (Manor-Shulman O, Beyene J, Frndova H, Parshuram CS. J Crit Care 2008;23(2):245–50); no adult figure of the same design was found, so it is used as an order-of-magnitude anchor. The rate was then chosen, in two-significant-figure steps, to reproduce the chart share, a rounded headline aggregate of the reference corpus. |
| `volumes.lab` | hospital | 3 | 11 | Authored (illustrative): lab draws (one specimen and one panel each) per hospital day, plus an admission bundle of 3, for ICU-level testing (repeated blood gases, chemistries, blood counts, coagulation) averaged over ward days. Chosen to reproduce the lab share, a rounded headline aggregate of the reference corpus. |
| `volumes.medication` | hospital | 5 | 9 | Authored (illustrative): medication orders per hospital day including order changes, plus 5 admission orders. Dispenses and administrations follow `chains`. |
| `volumes.output` | ICU | 0 | 22 | Authored (illustrative): output (urine) rounds per ICU day, about hourly urine output charting in critical care. |
| `volumes.icuMedication` | ICU | 0 | 19 | Authored (illustrative): standalone ICU administrations (infusions and their rate records) per ICU day. |
| `volumes.procedureEvent` | ICU | 1 | 2.5 | Authored (illustrative): ICU procedure events (lines, airways, catheters, imaging) per ICU day, plus one at admission. |
| `volumes.datetimeEvent` | ICU | 0 | 1.3 | Authored (illustrative): ICU datetime events (line and catheter insertion times) per ICU day. |

**Count-table groups.** These counts do not scale with length of stay (a visit or a coded summary), so they are authored
directly as small integers, identical in `default-model.json`:

| Group | short | medium | long | Rationale |
|---|---|---|---|---|
| `volumes.diagnosis` | 1, 3, 5, 6, 8, 10, 16 | 3, 6, 9, 11, 13, 16, 22 | 5, 10, 13, 16, 18, 21, 25 | Authored (illustrative): coded diagnoses per hospital stay, median about 10, capped at the catalog's distinct codes; HCUP National Inpatient Sample records carry up to 40 diagnosis codes per stay. |
| `volumes.procedure` | 0, 0, 0, 0, 1, 1, 3 | 0, 0, 0, 1, 1, 2, 5 | 0, 0, 1, 2, 3, 4, 10 | Authored (illustrative): coded ICD-10-PCS procedures per hospital stay. |
| `volumes.edDiagnosis` | 1, 1, 1, 2, 2, 3, 5 | 1, 1, 2, 2, 3, 3, 6 | 1, 1, 2, 3, 3, 4, 7 | Authored (illustrative): ED diagnoses per visit, slightly more for visits leading to longer stays. |
| `volumes.edProcedure` | 0, 0, 1, 1, 2, 3, 6 | 0, 1, 1, 2, 2, 3, 7 | 0, 1, 1, 2, 3, 4, 8 | Authored (illustrative): ED procedures (ECG, venipuncture, imaging) per visit. |
| `volumes.edMedication` | 0, 0, 1, 1, 2, 2, 5 | 0, 0, 1, 1, 2, 2, 5 | 0, 0, 1, 1, 2, 3, 6 | Authored (illustrative): ED medication dispenses per visit. |
| `volumes.edMedicationStatement` | 0, 1, 3, 5, 7, 9, 15 | same | same | Authored (illustrative): home medications reconciled per ED visit, median 5, as older inpatients commonly take five or more medications (polypharmacy). |
| `volumes.edTriage` | const 1 | const 1 | const 1 | Structural: one triage assessment (ESI acuity and pain score) per ED visit. |
| `volumes.edVitalSigns` | 2, 3, 4, 4, 5, 6, 9 | same | same | Authored (illustrative): ED vital-sign rounds per visit, about hourly over a 4–6 hour visit. |
| `volumes.microbiology` | 0, 0, 0, 0, 0, 0, 1 | 0, 0, 0, 0, 0, 0, 2 | 0, 0, 0, 0, 0, 1, 4 | Authored (illustrative): culture specimens per hospital stay; most stays send none, long stays one to four, so about a third of patients have any culture. |

**Calibration.** The rates were adjusted only in two-significant-figure steps, and only for chart and lab, until the
run totals above held: 9,652 resources (+3.8%) and 7,573,210 bytes (−8.8%) per patient, chart share 0.726, lab share
0.128. The lab share sits deliberately above the 0.12 headline: lab observations are the heaviest common kind
(~1,060 bytes against ~760 for charted ones), so it is the lever that kept bytes inside their tolerance while the
engine's shapes were lighter per resource than the reference corpus's. Engine version 3 left the volumes unchanged and
re-measured with the default messiness on: UCUM `system` and `code` on every quantity add about 0.56 MB per patient,
missing units remove some of it, and the duplicate faults add about 30 resources per patient, giving 9,683 resources
(+4.1%) and 8,079,039 bytes (−2.7%) per patient, chart share 0.726, lab share 0.128. Engine version 4 (systematic quirks
on by default) reshapes times only and adds no resource: 9,682 resources (+4.1%) and 8,079,039 bytes (−2.7%) per patient.
Engine version 5 (the medication element shapes, the US Core patient and encounter elements, nine-digit record numbers,
the chain shares rounded to two significant figures and the authored overrun) left the volumes unchanged; re-measured, it
needed no retuning: 9,676 resources (+4.0%) and 8,316,152 bytes (+0.2%) per patient, chart share 0.727, lab share 0.128,
top 1% of patients 7.9% of patient bytes,
all within tolerance. The observation, microbiology and procedure shapes (still engine version 5) left the volumes
unchanged but add text results (the ICU heart rhythm and the ED chief complaint) and bytes on every observation;
re-measured: 9,741 resources (+4.7%) and 9,039,438 bytes (+8.9%) per patient, chart share 0.729, lab share 0.127, top 1%
of patients 8.0% of patient bytes, all within tolerance but with margins of only about 0.3% (resources) and 1.1%
(bytes).

**Engine version 5 calibration.** The headline targets stay as they are; the standard shapes raised the bytes per
resource (every observation's `issued` and category display), so two rates moved one two-significant-figure step
each, the smallest change that brings both totals back well inside their bounds: `volumes.lab` 12 to 11 draws per hospital
day (first, as the lab share sat above its headline) and `volumes.chart` 130 to 120 rounds per ICU day. Lowering lab
alone cannot do it: at 11 draws a day the run measured 9,636 resources (+3.6%) and 8,917,551 bytes (+7.4%), with the
chart share up to 0.736 (0.004 from its bound), because charted observations are 70% of the bytes; dropping every
chart reference range as well would save only about 0.15 MB per patient (still about +5.6%). No presence share of the
standard shapes changed. Re-measured (seed 42, 500 patients, full density, quirks and messiness on): 9,050 resources
(−2.7%) and 8,398,107 bytes (+1.2%) per patient, chart share 0.719, lab share 0.126, top 1% of patients 7.9% of
patient bytes: margins of 2.3 percentage points on resources (−2.7% against ±5%) and 8.8 on bytes (+1.2% against
±10%). Re-authoring the medication presence shares and which formulary entries are infused (still engine version 5,
"Medication shapes" and items.drug below) changed no volume; re-measured: 9,050 resources (−2.7%) and 8,407,492 bytes
(+1.3%) per patient, chart share 0.719, lab share 0.126, top 1% of patients 7.9% of patient bytes, margins of 2.3 and
8.7 points, so no authored value was adjusted.

Ward doses follow their order's frequency and stop at the discharge, which gives about half of the doses that were planned at
7 orders a day and a planned median of 7: 8,813 resources (−5.2%) per patient. Two authored values restore the totals:
`volumes.medication` 7 to 9 orders per hospital day, and `chains.requestToAdministration.children` from a median of 7 and a
tail of 45 to 12 and 90 planned doses. Re-measured (seed 42, 500 patients, full density, quirks and messiness on): 9,087
resources (−2.3%) and 8,444,415 bytes (+1.7%) per patient, chart share 0.717, lab share 0.126, top 1% of patients 7.9% of
patient bytes; over 2,000 patients, 9,142 resources and 8,498,858 bytes per patient.
Measured rates at the engine version 4 calibration (before these steps): about 1,600 chart items, 24 output rounds and
20 ICU administrations per ICU day; 66 lab results (11 draws), 7 orders, 13 dispenses and 28 administrations per
hospital day.

`volumes.maxResourcesPerPatient` is unset (no heavy-tail cap); the largest 1% of patients hold about 8% of patient bytes,
below the plan's heavy-tail warning (15%).

## `chains`

| Chain | Source |
|---|---|
| `chains.requestToDispense` | Share 0.81: rounded headline aggregate of the reference corpus. Children (dispenses per dispensed order, median 2, tail to 8): authored (illustrative), daily or per-dose unit-dose dispensing over an order's life. |
| `chains.requestToAdministration` | Share 0.39: rounded headline aggregate of the reference corpus. Children (doses planned per administered order, median 12, tail to 90): authored (illustrative), three days of an order given every 6 hours, up to three weeks of it. The doses given are fewer: one every 24 h / doses per day of the order's `dosing.frequency` from the order on, each up to an hour (at most a quarter of the interval) late, until the discharge (constants in `DoseSchedule`, authored (illustrative): the hour is the usual window for a dose that is not time-critical). |
| `chains.testToOrganism` | Share 0.25 and children (organisms per positive culture, usually 1, up to 3): authored (illustrative). The share is only the fallback for tests without `positivity`; every default test sets its own (see `items.microTest`). |
| `chains.organismToSusceptibility` | Share 0.35: rounded headline aggregate of the reference corpus (about 65% of organisms have no susceptibility). Children (antibiotics per tested organism, median 10, up to 16): authored (illustrative), a typical automated susceptibility panel. |

## `items`

| Catalog | Source |
|---|---|
| `items.lab` | 33 LOINC codes (blood count, basic metabolic panel, magnesium and phosphate, coagulation, arterial blood gas, hepatic function, lactate) with UCUM units. Value quantiles authored around common adult reference intervals (Merck Manual Professional "Normal Laboratory Values"; MedlinePlus lab test pages), widened and skewed towards the abnormal results typical of hospitalised and critically ill patients. Every knot lies on the item's grid: the 1-2-5 step at or below a tenth of its reference interval (for example 0.5 g/dL for hemoglobin, 1 mmol/L for sodium, 0.01 for pH). `referenceLow`/`referenceHigh` are those common adult intervals. |
| `items.chart` | 11 LOINC codes charted in ICU rounds: heart rate, respiratory rate, pulse oximetry, temperature, systolic, diastolic and mean blood pressure, Glasgow coma score (3–15; Teasdale and Jennett, Lancet 1974), inhaled oxygen concentration and flow rate (21% is room air), and the 0–10 numeric pain score. Value quantiles authored (illustrative) around adult normal vital signs, skewed towards ICU physiology. Knots of items with a reference interval follow the same grid rule as `items.lab`; the scores and oxygen settings are whole numbers or one-decimal flow rates. |
| `items.output` | LOINC 9187-6 urine output in mL per charted interval; value quantiles authored (illustrative) around the normal adult output of about 0.5–1 mL/kg/h (0.5 mL/kg/h is the oliguria threshold of the KDIGO Clinical Practice Guideline for Acute Kidney Injury, 2012). |
| `items.edTriage` | LOINC 75636-1 Emergency Severity Index (levels 1–5, most ED patients level 2–3; AHRQ ESI Implementation Handbook) and LOINC 72514-3 numeric pain score 0–10. Weights authored (illustrative). |
| `items.edVitalSigns` | The six vital-sign LOINC codes of `items.chart`, with value quantiles authored (illustrative) for a less acute ED population, on the same grid. |
| `items.drug` | RxNorm ingredient concepts of a generic inpatient formulary (analgesics, anticoagulants, antibiotics, diuretics, beta blockers, antiemetics, electrolytes, fluids, vasopressors), verified with RxNav. Weights authored (illustrative). `dosing` authored (illustrative): a typical adult dose of each drug as labelled in its US prescribing information (DailyMed), for example acetaminophen 1000 mg by mouth every 6 hours, enoxaparin 40 mg subcutaneously daily, vancomycin 1000 mg intravenously twice a day infused over 60 minutes, potassium chloride 20 meq by mouth twice a day; doses and rates in UCUM; routes from the FHIR R4 SNOMED CT Route Codes example value set (26643006 oral, 34206005 subcutaneous, 47625008 intravenous); methods from the FHIR R4 SNOMED CT Administration Method Codes value set (421521009 swallow, 422145002 inject, 418283001 administer); frequencies from the FHIR R4 timing abbreviations (HL7 v3 GTSAbbreviation: QD, BID, Q4H, Q6H, Q8H). An ICU administration of an entry with a `rate` is an infusion lasting its dose over its rate, at a time that fits the ICU stay; in a stay too short for it, it runs throughout and records the part of the dose given. One without a rate is a single dose at an instant. Which entries carry a `rate` follows how each drug's usual adult dose is given, per its US prescribing information and ICU practice, decided drug by drug: intravenous fluids (sodium chloride, the maintenance fluid of `items.compound`) and vasopressors (norepinephrine) run continuously; vancomycin (over at least 60 minutes), ceftriaxone (over 30 minutes) and piperacillin/tazobactam (over 30 minutes) are labelled as intermittent intravenous infusions; morphine stands for the continuous opioid infusion of ICU analgosedation (Devlin JW, et al. Clinical Practice Guidelines for the Prevention and Management of Pain, Agitation/Sedation, Delirium, Immobility, and Sleep Disruption in Adult Patients in the ICU. Crit Care Med 2018;46(9):e825–e873); the rest are oral or subcutaneous doses or intravenous boluses (furosemide, pantoprazole, ondansetron and glucose are pushed). Rates (for example sodium chloride 100 mL/h, norepinephrine 5 ug/min, ceftriaxone 2 g/h) are authored (illustrative) typical values. The infusion share is not set: it follows from that per-drug choice and the authored weights, and rated entries carry about 0.37 of the formulary weight (23 of 63). The ingredient-only drugs have no dosing. |
| `items.compound` | Two common combinations of `items.drug` ingredients (piperacillin/tazobactam; dextrose/sodium chloride/potassium chloride maintenance fluid). Weights authored (illustrative). `code`: each combination's RxNorm multiple-ingredient concept (74169 piperacillin / tazobactam; 216554 glucose / potassium chloride / sodium chloride), verified with RxNav. `dosing` authored (illustrative) as for `items.drug`: piperacillin/tazobactam 4.5 g intravenously every 6 hours (9 g/h over 30 minutes) and maintenance fluid 1000 mL daily at 100 mL/h. The compound Medication's narrative is its display in one paragraph (authored neutral narrative). |
| `items.homeMedication` | 20 RxNorm ingredient concepts among the most prescribed US outpatient drugs (statins, antihypertensives, metformin, levothyroxine, proton pump inhibitors, anticoagulants), verified with RxNav. Weights authored (illustrative). |
| `items.diagnosis` | 25 ICD-10-CM codes (CDC/NCHS) among the most common inpatient principal and secondary diagnoses (hypertension, hyperlipidemia, diabetes, kidney failure, heart failure, sepsis, pneumonia). Weights authored (illustrative). |
| `items.procedure` | 12 ICD-10-PCS codes (CMS) of common inpatient and ICU procedures (transfusion, central lines, intubation, mechanical ventilation by duration, dialysis, endoscopy, coronary stenting). Weights authored (illustrative). |
| `items.edProcedure` | 9 SNOMED CT procedures common in ED visits (ECG, venipuncture, chest X-ray, IV cannulation, CT head). Weights authored (illustrative). |
| `items.icuProcedure` | 12 SNOMED CT ICU procedures (mechanical ventilation, central and arterial lines, catheters, transfusion, dialysis, bronchoscopy). Weights authored (illustrative). |
| `items.datetimeEvent` | 5 SNOMED CT line, catheter, airway and dialysis events. Weights authored (illustrative). |
| `items.microTest` | 6 LOINC culture tests with HL7 v2-0487 specimen types. Weights authored (illustrative; blood and urine cultures dominate). `positivity` per test is authored within published culture yields (Miller et al., "A Guide to Utilization of the Microbiology Laboratory for Diagnosis of Infectious Diseases", Clin Infect Dis 2018;67:e1–e94, and the literature it reviews): blood 0.08 (true-positive yield of roughly 5–10%), urine 0.30, sputum 0.40, wound 0.55, stool 0.03 (bacterial stool cultures rarely grow a pathogen) and CSF 0.04. |
| `items.organism` | 13 SNOMED CT organisms, the common hospital isolates. Weights authored (illustrative), ordered after the pathogen frequencies the CDC National Healthcare Safety Network reports for adult healthcare-associated infections (Weiner-Lastinger LM, et al. Infect Control Hosp Epidemiol 2020;41(1):1–18). |
| `items.antibiotic` | 17 LOINC susceptibility codes. Weights and `resistant`/`intermediate` shares authored (illustrative): round values in the range of published US hospital antibiograms, marginal over organisms. |

### Medication shapes

The medication kinds carry acute-care element shapes (engine version 5). Which forms a kind writes, and at what share,
are constants in `MedicationsProvider`, not model values. Every share is authored for an electronic inpatient medication
record from the FHIR R4 or pharmacy-practice rationale below; the rationale was written first and the share derived
from it as a round value. None is measured on any dataset. An order's shares are of all orders.

| Share | Value | Rationale |
|---|---|---|
| Orders coding their drug inline | 0.05 | FHIR R4 `MedicationRequest.medication[x]` is a `CodeableConcept` or a `Reference(Medication)`, and US Core lets a server use either. An EHR export references the Medication resource of a formulary item (form and ingredients) and codes inline only when the pharmacy has no formulary record: non-formulary, free-text and patient's-own-supply orders, which a hospital formulary exists to keep rare. Authored as one order in twenty; such an order carries nothing else. |
| Orders with a dispense request | 0.75 | R4 `dispenseRequest` is the order's supply authorization, here a validity period from the order to the discharge. A continuing order the pharmacy supplies over its life carries one; a one-time or stat dose given at once from ward stock does not. One-time and stat orders authored as one catalog order in five: 0.95 × 0.8 ≈ 0.75. |
| Orders with a structured dose | 0.85 | Inpatient order entry captures a discrete dose for dose-based orders, written as `doseAndRate.doseQuantity`; protocol, sliding-scale and titration orders state the dose only in text. Those authored as one catalog order in ten: 0.95 × 0.9 ≈ 0.85. |
| Orders with a frequency code | 0.5 | R4 `Timing.code` takes the HL7 timing abbreviations (BID, Q6H...), and only a scheduled order on such a standard frequency has one; as-needed, one-time and stat orders, continuous infusions and institution-specific schedules do not. Authored as about half of catalog orders: 0.95 × 0.5 ≈ 0.5. |
| Ward administrations with a dosage | 0.95 | R4 `MedicationAdministration.dosage` is optional, but a bar-code electronic administration record documents the dose given at every administration; it is absent only where the dose is implied by a single-unit product documented as given. Authored as one administration in twenty without it. |

The rare maximum dose per day (the frequency's doses a day per one day) has one rate, 0.005, on orders and hospital
dispenses alike, authored (illustrative) as a round value marking the element as rare. Every other element of a dosage
is written whenever the picked entry has `dosing`: an order's text (dose, unit and frequency code) and route; a
dispense's frequency code and route; an infused entry's duration on orders and dispenses; an ICU administration's
method and dose, the category `inpatient` (HL7 `medication-admin-category`) and, for an entry with a rate, its rate. A
dosage's text and every coding of these elements are authored from the public sources above.

### Observation, microbiology and procedure shapes

The observation, microbiology, procedure and condition kinds carry FHIR R4 Observation, Procedure and Condition elements
(engine version 5). The shares, lags and vocabularies are constants in `ChartingProvider`, `LabsProvider` and
`MicrobiologyProvider`, not model values; the procedure categories and body sites are `items.icuProcedure` entry fields.
Every share, lag and weight is **authored (illustrative)**, chosen by hand with the rationale below; none is measured on
any dataset. Codes and displays were checked as above (the HL7 `observation-category`, `condition-category` and
`data-absent-reason` code systems with `$lookup` on `tx.fhir.org/r4`).

| Element | Source |
|---|---|
| Observation `category` display, Condition `category` display | The code systems' own displays: `observation-category` (Vital Signs, Exam, Procedure, Survey, Laboratory) and `condition-category` (Encounter Diagnosis). |
| Charting `issued` | Every ICU chart, output, ED triage and ED vital-sign round, and every ICU datetime event, is issued once, a uniform instant 1 to 60 minutes after it is charted: authored (illustrative), a nurse validating the flowsheet within the hour. |
| Blood pressure | Every tier correlates the normal scores of a round's diastolic, mean and systolic pressures (0.85 diastolic with systolic, 0.96 diastolic with mean, 0.94 mean with systolic) and orders their values: diastolic, at least 5 mmHg more the mean, at least 5 more the systolic, with a pulse pressure of at least 20 (constants in `BloodPressureGroup`; in a model whose pressures lie closer, at most 0.4 of the distance between their medians). Authored (illustrative): the mean's correlations are what a mean of the diastolic plus a third of the pulse pressure gives, and a pulse pressure below a quarter of the systolic is the usual sign of a critically low stroke volume. The marginals stay those of `items.chart` and `items.edVitalSigns`. |
| Lab `issued` | Every result of a lab draw is issued together, a uniform instant 30 minutes to 4 hours after collection: authored (illustrative) around routine inpatient chemistry and haematology turnaround times. |
| ICU chart `referenceRange` | 0.2 of ICU chart rounds carry each item's model `referenceLow`/`referenceHigh` (the `items.chart` intervals above) in the value's unit: authored (illustrative), flowsheet exports attaching normal ranges to some rows. |
| ICU chart `valueString` | 0.1 of ICU chart rounds also chart the heart rhythm, LOINC 8884-9 Heart rate rhythm, as text, under the observation category `exam` (a finding of the cardiac examination rather than a vital sign): sinus rhythm 0.55, sinus tachycardia 0.18, atrial fibrillation 0.14, sinus bradycardia 0.07, paced rhythm 0.04, atrial flutter 0.02, authored (illustrative), mostly sinus with atrial fibrillation in about one ICU patient in seven, within the range reviews of critical care arrhythmias describe. |
| ED triage `valueString` | Every triage assessment records the chief complaint, LOINC 8661-1 Chief complaint - Reported, as text: shortness of breath 0.16, chest pain 0.14, abdominal pain 0.14, fever 0.10, weakness 0.10, altered mental status 0.09, fall 0.09, syncope 0.06, nausea and vomiting 0.06, headache 0.06, authored (illustrative) after the leading reasons for ED visits that the CDC National Hospital Ambulatory Medical Care Survey publishes, weighted towards complaints of patients who are admitted. |
| ED vital signs `dataAbsentReason` | 0.02 of ED vital-sign results are not performed, written with status `cancelled` and `data-absent-reason` `not-performed` in place of a value: authored (illustrative), a measurement skipped in a busy department. |
| Lab `dataAbsentReason`, `note` | 0.005 of lab draws are rejected by the laboratory: each result of the draw is written with status `cancelled` (never `corrected`), `data-absent-reason` `not-performed` and the authored neutral note "Specimen rejected as unsuitable for testing; recollection requested." instead of a value and interpretation: authored (illustrative), within the specimen rejection rates of under 1% that laboratory quality studies report. |
| Microbiology `effectiveDateTime`, `issued` | Every result is effective when its specimen was collected and issued when its stage is reported: a culture 18 to 48 hours after collection (overnight incubation before the first reading), an organism 6 to 24 hours after its culture, and its susceptibilities together 16 to 48 hours after the organism (CLSI M07 broth dilution is read after 16 to 20 hours), each uniform: authored (illustrative) around routine culture turnaround. Results may be issued after the discharge. |
| Microbiology `hasMember` | A culture lists the organisms it grew and an organism its susceptibilities as `hasMember` (FHIR R4 Observation grouping), and each child keeps its `derivedFrom`. |
| Susceptibility `valueQuantity` | 0.8 of susceptibilities also report a minimum inhibitory concentration in µg/mL (UCUM `ug/mL`) beside the S, I or R interpretation: a two-fold dilution step (0.25, 0.5, 1, 2, 4, 8, 16, 32), uniform within the interpretation's band (S 0.25–1, I 2, R 4–32), with comparator `<=` at the lowest step and `>=` at the highest. Authored (illustrative): the share stands for the results read from MIC panels rather than disk diffusion, and the bands are not any antibiotic's breakpoints. |
| `items.icuProcedure` `category`, `bodySite` | SNOMED CT, from the FHIR R4 Procedure Category example value set where it fits: 387713003 Surgical procedure for the line, catheter, tube and airway insertions (invasive device insertions, which ICD-10-PCS also files in its Medical and Surgical section), 103693007 Diagnostic procedure for echocardiography and bronchoscopy, and 277132007 Therapeutic procedure for ventilation, transfusion and renal replacement. Body sites from the SNOMED CT body structure hierarchy, one per procedure where it has a site: 12123001 Internal jugular vein structure for the central line (the commonest ICU access site), 45631007 Structure of radial artery for the arterial line, 13648007 Urethral structure, 45206002 Nasal structure, 44567001 Tracheal structure, 80891009 Heart structure and 955009 Bronchial structure; authored. |

Also written, as FHIR R4 defines them: lab results' `interpretation` (H, L, N) against the item's reference range, the
organism and susceptibility `encounter` and `specimen` references, the organism's SNOMED CT `valueCodeableConcept` and
the lab specimen type's display. Left out by design: an ED observation's `partOf` (the model emits no triage procedure for it to be part of), a blood pressure panel with
`component`s (the separate systolic and diastolic results are the learner's and the catalogs' unit of an item), a lab
`valueQuantity.comparator` (no default lab item has a reportable limit inside its distribution), a susceptibility `note`
(no comment is specific enough to an authored result to be worth writing) and an ad hoc extension (no FHIR R4 or US Core
extension carries the information).

## `panels`

Panels group `items.lab` codes as a laboratory runs them on one specimen: blood count (9), basic metabolic (8), magnesium
and phosphate (2), coagulation (3), arterial blood gas (5), hepatic function (5) and lactate (1). Weights authored
(illustrative): blood counts and chemistries are ordered most often. Correlation matrices are authored (illustrative)
from common physiology on a round grid and checked positive definite: hematocrit tracks hemoglobin (0.95, authored:
hematocrit is about three times hemoglobin, the clinical "rule of three", so the two move almost together) and both
track the red cell count (0.9); PT tracks INR (0.97, authored: INR is computed from PT as (PT / mean normal PT) raised to
the reagent's ISI, a monotone function of it); sodium tracks chloride; urea nitrogen tracks creatinine; pH tracks base excess and opposes pCO2; ALT tracks AST;
bicarbonate tracks base excess. Unlisted pairs are 0.

## `baselines`

Authored (illustrative) from common physiology: values that are stable within a patient (red cell indices, creatinine, albumin,
alkaline phosphatase, Glasgow coma score) have a large between-patient share and a high lag-1 coefficient; acute
markers (lactate, potassium, glucose, blood gas pO2, pain) a small share and a low coefficient; vital signs drift
slowly. The default `correlated` tiers read both values, `baseline` only the share.
