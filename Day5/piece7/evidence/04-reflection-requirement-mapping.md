# Reflection vs the four assessment questions

Source: `../reflection.md`. The original handwritten text was transcribed and left unchanged. Four paragraphs were added at the author's direction, each wrapped in `<!-- ADDED Qn -->` markers.

**Word count (body only; markers, header and notes excluded): 572** = 381 original + 191 added (Q1 47, Q2 69, Q3 36, Q4 39). The target was about 500; the author accepted the overshoot.

| # | Question | Status | Where answered |
|---|---|---|---|
| 1 | What part of the week did AI accelerate most? Be specific: a piece, a refactor, a test. | **ANSWERED** | Added Q1 paragraph: the Day 5 N+1 query optimization. It names the piece, what AI did (found repeated calls, refactored the query, created performance tests) and a number (51 database calls down to 1). |
| 2 | Where did AI suggest something subtly wrong? How did you catch it? | **ANSWERED** | Added Q2 paragraph: the Polly retry test assumed delays always increase; exponential backoff with jitter does not guarantee that. It was caught by the targeted mutation checks, which exposed the assertion as flaky by design, and it was replaced by a mean-over-100-runs comparison. |
| 3 | Weakest competency from the week's list, and a plan before Week 2? | **ANSWERED** | Added Q3 paragraph: C# and .NET internals without AI; plan is small programs, manual debugging, reading code and explaining each change before accepting it. |
| 4 | What surprised you about the pace? | **ANSWERED** | Added Q4 paragraph: basic C# to a deployed, authenticated API on Azure in one week, with significant human review effort still needed. |

Result: **4 of 4 answered.**

## Verification of the added claims against existing evidence
- **Q1 (51 to 1): verified.** Piece 1 `DIAGNOSIS.md` and `evidence/before-analysis.txt` show 52 spans (51 database) before the fix; `after-analysis.txt` shows 2 spans (1 database) after.
- **Q2 (Polly): verified as to substance.** Piece 6 documents a jitter assertion that was flaky by design, found by the mutation checks and fixed (`Day5/piece6/README.md`, `evidence/04-mutation-checks.txt`). The retained test compares mean delays over 100 runs: 442, 571 and 1,039 ms. Piece 6 does not record that AI wrote the original test; that attribution is the author's statement.
- Note: Piece 6's `evidence/01-retry-logs.txt` quotes one run (200.1, 643.1, 781.1 ms) as "not strictly increasing", but those three values do increase. It is not relied on here.
- Q3 and Q4 are personal statements and cannot be verified from the repository.
