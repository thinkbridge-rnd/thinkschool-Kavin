import { FormControl } from '@angular/forms';
import { describe, it, expect } from 'vitest';
import {
  MAX_AUTHOR_LENGTH,
  MAX_LENGTH_ERROR,
  MAX_TEXT_LENGTH,
  REQUIRED_ERROR,
  dotNetTrim,
  trimmedLength,
  trimmedMaxLength,
  trimmedRequired,
} from './quote-validators';

// Pure unit tests: no TestBed, no HTTP. They pin the client rules to Quote.Create on the API
// (QuotesApi/Models/Quote.cs): trim first, then 1..200 (author) and 1..1000 (text) UTF-16 units.
const run = (value: string | null, max: number): string[] => {
  const control = new FormControl<string | null>(value);
  const errors = { ...trimmedRequired(control), ...trimmedMaxLength(max)(control) };
  return Object.keys(errors);
};

describe('dotNetTrim', () => {
  it('dotNetTrim_PaddedValue_RemovesLeadingAndTrailingWhitespaceOnly', () => {
    expect(dotNetTrim('  \t Ada Lovelace \n ')).toBe('Ada Lovelace');
    expect(dotNetTrim(' a  b ')).toBe('a  b');
  });

  it('dotNetTrim_NullOrUndefined_ReturnsEmptyString', () => {
    expect(dotNetTrim(null)).toBe('');
    expect(dotNetTrim(undefined)).toBe('');
  });

  it.each([
    ['NBSP U+00A0', ' '],
    ['NEXT LINE U+0085 (.NET trims it, JavaScript trim() does not)', '\u0085'],
    ['LINE SEPARATOR U+2028', ' '],
    ['PARAGRAPH SEPARATOR U+2029', ' '],
    ['IDEOGRAPHIC SPACE U+3000', '　'],
    ['EM SPACE U+2003', ' '],
    ['VERTICAL TAB U+000B', '\u000b'],
  ])('dotNetTrim_Whitespace_%s_IsRemoved', (_name, ch) => {
    expect(dotNetTrim(`${ch}x${ch}`)).toBe('x');
  });

  it.each([
    ['ZERO WIDTH NO-BREAK SPACE U+FEFF (JavaScript trim() removes it, .NET does not)', '﻿'],
    ['ZERO WIDTH SPACE U+200B', '​'],
  ])('dotNetTrim_NotWhitespaceInDotNet_%s_IsKept', (_name, ch) => {
    expect(dotNetTrim(`${ch}x${ch}`)).toBe(`${ch}x${ch}`);
  });

  it('dotNetTrim_DifferenceFromJavaScriptTrim_IsDocumentedByTheTwoCharacters', () => {
    expect('﻿x'.trim()).toBe('x');
    expect(dotNetTrim('﻿x')).toBe('﻿x');
    expect('\u0085x'.trim()).toBe('\u0085x');
    expect(dotNetTrim('\u0085x')).toBe('x');
  });
});

describe('trimmedLength', () => {
  it('trimmedLength_EmojiSurrogatePair_CountsTwoUtf16Units', () => {
    expect(trimmedLength('😀')).toBe(2);
  });

  it('trimmedLength_PaddedValue_IgnoresPadding', () => {
    expect(trimmedLength('   abc   ')).toBe(3);
  });
});

describe('trimmedRequired', () => {
  it.each([
    ['empty string', ''],
    ['spaces', '    '],
    ['tabs and newlines', '\t\n\r'],
    ['NBSP only', '  '],
    ['NEL only', '\u0085'],
    ['null', null],
  ])('trimmedRequired_%s_IsInvalid', (_name, value) => {
    expect(run(value, 200)).toContain(REQUIRED_ERROR);
  });

  it.each(['a', ' a ', '﻿', '😀'])('trimmedRequired_%j_IsValid', (value) => {
    expect(run(value, 200)).toEqual([]);
  });
});

describe('trimmedMaxLength author (200)', () => {
  it('author_OneCharacter_IsValid', () => expect(run('a', MAX_AUTHOR_LENGTH)).toEqual([]));
  it('author_Exactly200_IsValid', () =>
    expect(run('a'.repeat(200), MAX_AUTHOR_LENGTH)).toEqual([]));
  it('author_201_IsInvalidWithActualLength', () => {
    const control = new FormControl('a'.repeat(201));
    expect(trimmedMaxLength(MAX_AUTHOR_LENGTH)(control)).toEqual({
      [MAX_LENGTH_ERROR]: { max: 200, actual: 201 },
    });
  });
  it('author_200WithPaddingRawLength210_IsValidBecauseTheApiTrimsFirst', () =>
    expect(run(`     ${'a'.repeat(200)}     `, MAX_AUTHOR_LENGTH)).toEqual([]));
  it('author_201WithPadding_IsInvalid', () =>
    expect(run(`  ${'a'.repeat(201)}  `, MAX_AUTHOR_LENGTH)).toEqual([MAX_LENGTH_ERROR]));
  it('author_100Emoji200Units_IsValid', () =>
    expect(run('😀'.repeat(100), MAX_AUTHOR_LENGTH)).toEqual([]));
  it('author_101Emoji202Units_IsInvalid', () =>
    expect(run('😀'.repeat(101), MAX_AUTHOR_LENGTH)).toEqual([MAX_LENGTH_ERROR]));
  it('author_199CharsPlusOneEmoji201Units_IsInvalid', () =>
    expect(run(`${'a'.repeat(199)}😀`, MAX_AUTHOR_LENGTH)).toEqual([MAX_LENGTH_ERROR]));
});

describe('trimmedMaxLength text (1000)', () => {
  it('text_OneCharacter_IsValid', () => expect(run('t', MAX_TEXT_LENGTH)).toEqual([]));
  it('text_Exactly1000_IsValid', () => expect(run('t'.repeat(1000), MAX_TEXT_LENGTH)).toEqual([]));
  it('text_1001_IsInvalid', () =>
    expect(run('t'.repeat(1001), MAX_TEXT_LENGTH)).toEqual([MAX_LENGTH_ERROR]));
  it('text_1000WithPadding_IsValid', () =>
    expect(run(`\n  ${'t'.repeat(1000)}  \n`, MAX_TEXT_LENGTH)).toEqual([]));
  it('text_500Emoji1000Units_IsValid', () =>
    expect(run('😀'.repeat(500), MAX_TEXT_LENGTH)).toEqual([]));
  it('text_501Emoji1002Units_IsInvalid', () =>
    expect(run('😀'.repeat(501), MAX_TEXT_LENGTH)).toEqual([MAX_LENGTH_ERROR]));
  it('text_InnerNewlinesCountAsCharacters', () =>
    expect(run(`${'t'.repeat(999)}\nx`, MAX_TEXT_LENGTH)).toEqual([MAX_LENGTH_ERROR]));
});

describe('limits mirror the API constants', () => {
  it('limits_AuthorAndText_Are200And1000', () => {
    // Quote.MaxAuthorLength / Quote.MaxTextLength in QuotesApi/Models/Quote.cs lines 5-6.
    expect(MAX_AUTHOR_LENGTH).toBe(200);
    expect(MAX_TEXT_LENGTH).toBe(1000);
  });
});
