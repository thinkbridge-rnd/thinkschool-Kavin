import { AbstractControl, ValidationErrors, ValidatorFn } from '@angular/forms';

// Mirrors QuotesApi.Models.Quote (MaxAuthorLength / MaxTextLength).
export const MAX_AUTHOR_LENGTH = 200;
export const MAX_TEXT_LENGTH = 1000;

// The API calls .NET string.Trim(), which removes exactly char.IsWhiteSpace characters:
// U+0009-U+000D, U+0020, U+0085, U+00A0, U+1680, U+2000-U+200A, U+2028, U+2029, U+202F,
// U+205F and U+3000. JavaScript's String.trim() differs in two places: it also removes
// U+FEFF (which .NET keeps) and it keeps U+0085 (which .NET removes). Using the .NET set keeps
// the counted length identical to what the server validates and stores.
const DOTNET_WHITESPACE = String.raw`\u0009-\u000d \u0085   -     　`;
const LEADING = new RegExp(`^[${DOTNET_WHITESPACE}]+`);
const TRAILING = new RegExp(`[${DOTNET_WHITESPACE}]+$`);

export function dotNetTrim(value: string | null | undefined): string {
  return (value ?? '').replace(LEADING, '').replace(TRAILING, '');
}

// String.length counts UTF-16 code units, the same unit as .NET string.Length, so an emoji
// (a surrogate pair) counts as 2 on both sides.
export function trimmedLength(value: string | null | undefined): number {
  return dotNetTrim(value).length;
}

export const REQUIRED_ERROR = 'trimmedRequired';
export const MAX_LENGTH_ERROR = 'trimmedMaxLength';

export interface TrimmedMaxLengthError {
  readonly max: number;
  readonly actual: number;
}

// Not Validators.required: that accepts "   ". Not Validators.maxLength: it counts untrimmed
// text, so a valid padded value would be rejected.
export const trimmedRequired: ValidatorFn = (control: AbstractControl): ValidationErrors | null =>
  trimmedLength(control.value as string | null) === 0 ? { [REQUIRED_ERROR]: true } : null;

export function trimmedMaxLength(max: number): ValidatorFn {
  return (control: AbstractControl): ValidationErrors | null => {
    const actual = trimmedLength(control.value as string | null);
    const error: TrimmedMaxLengthError = { max, actual };
    return actual > max ? { [MAX_LENGTH_ERROR]: error } : null;
  };
}
