# Sources of the shipped overlays

The overlays under `overlays/` are authored illustrations of the overlay format (docs page `fhir-fakes-cohorts.md`, "Overlays"). They are rounded and neutral,
and carry no value from the reference corpus or any other dataset: none was estimated from data.

- **`septic-icu.json`** has round illustrative values: 15% of patients with an ICU stay, ICU chart density 1.4,
  a sepsis diagnosis (ICD-10-CM `A41.9`, already in the default model's `items.diagnosis`) recorded at each ICU start, and
  lactate (LOINC `2524-7`) rising to 2.5 times its value over six hours, then holding there. The 2.5 is round and
  illustrative; it does not describe any cohort.
- **`icu-heavy.json`** applies to 30% of patients with an ICU stay. It uses round density factors: 2 for charting and outputs,
  1.5 for ICU procedures, medications and datetime events. It cannot add ICU stays, because the skeleton always comes from the
  base model; for more ICU patients, raise `topology.icuShare` in a model layer.
- **`older-adult-renal.json`** applies to half of the patients aged 75 or more at their first admission. Its creatinine
  (LOINC `2160-0`) and urea nitrogen (`3094-0`) quantile knots are the default model's authored knots moved up by round amounts.
  This reflects the general clinical observation that renal reserve declines with age; it is not fitted to anything. It
  stands in for a "pediatric shift" illustration. The default population has no patients under 18, and a pediatric shift is a
  population change, which an overlay cannot make (it belongs in a model layer).
