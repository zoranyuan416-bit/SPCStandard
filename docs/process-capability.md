# ProductDay process capability

The `/ProcessCapability` page and `/api/spc/process-capability` route read the
same ProductDay measurement scope as the chart: a site-local day or calendar
month, optional product/SN, Tester, test nest, temperature, parameter and unit
filters, and a left-closed/right-open UTC range. The route requires the normal
application cookie and does not change ProductDayChart rules or control lines.

## Limits and values

Each card resolves limits only when the current `RuleItem` matches the stored
standard-part ID, temperature, item code, item name and unit. The RuleItem's
`Lower`, `Upper` and `Target` become LSL, USL and Target. Missing, duplicated,
inverted or identity-mismatched rules leave LSL/USL and all capability indices
null and include a reason in the response. A stored `Actual` of zero is valid;
missing `Actual` remains invalid and is never converted to zero.

## Statistical method

For valid values `x` and sample count `n >= 2`, the overall sample standard
deviation is:

```
s_overall = sqrt(sum((x - mean)^2) / (n - 1))
Pp  = (USL - LSL) / (6 * s_overall)
Ppk = min((USL - mean) / (3 * s_overall),
          (mean - LSL) / (3 * s_overall))
```

Cp/Cpk use `s_within`. A real subgroup is the set of rows sharing one
`SpcTestId`; when at least two such subgroups each contain at least two valid
values, `s_within` is the pooled sample standard deviation using the sum of
within-subgroup sums of squares divided by `sum(groupCount - 1)`. If that
condition is not met, the service uses consecutive valid rows in time order
(an invalid row breaks the sequence):

```
s_within = mean(abs(x[i] - x[i - 1])) / d2, where d2 = 1.128
```

The card labels this fallback as `MovingRange`; pooled groups are labelled
`WithinSubgroup`. Zero sigma, fewer than two valid values, missing limits and
numeric overflow produce null metrics with an explicit reason. Pass ratio is
the valid values within the inclusive LSL/USL interval divided by valid count,
so a real ratio of zero is preserved.
