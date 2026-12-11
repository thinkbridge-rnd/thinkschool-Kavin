# Independent GitHub Copilot reviews: record of what I was told

**This is NOT the Copilot report.** I never saw either report. Everything below was given to me by Kavin in chat instructions, and I have not independently confirmed it. Where I do not have the original wording of a finding, I say so rather than reconstruct it.

## Scores (user-provided)

| Review | Overall | Detail | Verdict |
|---|---|---|---|
| First | 79/100 | Architecture 84, security 76, reliability 70, cost 85, compliance 80. 0 critical, 1 high, 4 medium, 11 low | Conditional go |
| Second | 82/100 | Architecture 86, security 81, reliability 77, cost 86, compliance 84. Six new findings, N1 to N6 | Conditional go |

## Limits of the reviews (as told to me)

- First review: Copilot's shell execution was blocked, so it ran no commands. Its findings were verified independently before being applied.
- Second review: its evidence about `azd publish` came from `azd`'s **main branch** source, not necessarily the installed 1.40.2. I could not read the 1.40.2 source; I checked what I could from the installed binary and a real `azd publish` run that failed before building (`evidence/07`, README section 6).

## First review: findings whose original meaning I was given

| ID | Original severity | Meaning |
|---|---|---|
| H1 | High | `azd down` can delete the entire resource group |
| M1 | Medium | Missing or incorrect `AZURE_RESOURCE_GROUP` configuration |
| M2 | Medium | Health probes missing from the initial deployment |
| M3 | Medium | Anonymous BCrypt login without rate limiting |
| M4 | Medium | Missing assessment evidence |
| L3 | Low | Plain Container Apps secret and privileged access risk |
| L6 | Low | Global registry name availability |
| L11 | Low | AcrPull permission propagation delay |

My earlier version of this file described H1, M1, M2, L3, L6 and L11 with wrong meanings (for example L6 as the registry authorization mode and L3 as key printing). That was my inference from a grouped instruction, not the review text. It is corrected here and in README section 14.

Original wording **not available to me** for: L1, L2, L4, L5, L7, L8, L9, L10 (the other 8 of the 16 findings: 1 high, 4 medium, 11 low in total). Topics in README section 14.1 for those are my earlier reading and are labelled unconfirmed.

## Second review: new findings (as given)

N1 use `azd`-native publishing, manual SDK publishing only as fallback (with `-r linux-x64`); N2 inaccurate image-naming comment in `azure.yaml`; N3 build evidence descriptions must separate local and real builds; N4 verify the real deployment scope; N5 cleanup documentation (`azd down`, tagged resources, role assignment); N6 finding mappings and the review summary must use the original IDs and not be presented as Copilot's report. Resolutions are in README section 14.2.

M3 decision: accepted limitation for the temporary deployment, no source change (README section 8).
