| Step | Author dirty / !dirty / touched / invalid | Text dirty / !dirty / touched / invalid | Form dirty / touched / invalid | Errors shown |
|---|---|---|---|---|
| 1 fresh form (component created, panel collapsed) | F / T / F / T | F / T / F / T | F / F / T | 0 |
| 2 opened; Author focused, not edited | F / T / F / T | F / T / F / T | F / F / T | 0 |
| 3 blur Author without editing | F / T / T / T | F / T / F / T | F / T / T | 1 |
| 4 type valid text in Author | T / F / T / F | F / T / F / T | T / T / T | 0 |
| 5 blur Author after editing | T / F / T / F | F / T / F / T | T / T / T | 0 |
| 6 clear the previously entered Author text | T / F / T / T | F / T / T / T | T / T / T | 2 |
| 7 invalid submission (both fields empty) | T / F / T / T | F / T / T / T | T / T / T | 2 |
| 8 failed submission (500), draft kept | T / F / T / F | T / F / T / F | T / T / F | 0 |
| 9 successful submit, reset, reopened | F / T / F / T | F / T / F / T | F / F / T | 0 |
| 10 cancel (after typing + blur), reopened | F / T / F / T | F / T / F / T | F / F / T | 0 |
