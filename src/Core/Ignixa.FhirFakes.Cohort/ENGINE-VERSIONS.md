# Engine versions

Any byte change to existing generated output bumps `CohortInfo.EngineVersion` and adds a row here.

| Version | Change |
|---|---|
| 1 | Initial engine |
| 2 | Encounter location, partOf, serviceProvider, hospitalization; ED and ICU charting kinds; source-style business identifiers on every kind |
| 3 | Messiness on by default: graph faults (dropped discharge disposition, exact and identifier duplicates, corrected status, boilerplate narrative), default fault rates in the default model, UCUM `system` and `code` on every quantity |
| 4 | Systematic quirks on by default |
| 5 | Acute-care element shapes (medication kinds; US Core patient and encounter elements; FHIR R4 observation, microbiology, procedure and condition elements); nine-digit medical record numbers; authored hospital last-location overrun |
