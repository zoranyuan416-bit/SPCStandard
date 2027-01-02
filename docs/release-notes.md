# Release notes

## 1.0.5

- Added a separate cookie-authenticated ProductDay process-capability API and responsive print-friendly analysis page.
- Added explicit Pp/Ppk overall sample sigma and Cp/Cpk within-subgroup or moving-range (d2=1.128) methods, with nullable metrics and reasons for missing prerequisites.
- Added strict RuleItem matching for standard part, temperature, parameter, unit, LSL and USL, plus trend/distribution visualizations and regression coverage.

## 1.0.4

- Added snapshot-backed ProductDay CSV and XLSX exports with shared points, limits, rule status, and truncation metadata.
- Improved the ProductDay snapshot summary and print view while keeping server results authoritative.

## 1.0.3

- Added the ProductDay report snapshot v1 API and cookie-authenticated route.
- Added a server-backed full-report print entry that renders parameter cards, measurement specifications, control lines, Rule 1/3/8, PTS and status from one snapshot.
- Preserved ProductDay month filtering, empty-month axes, and the 20,000-point truncation indicator.
