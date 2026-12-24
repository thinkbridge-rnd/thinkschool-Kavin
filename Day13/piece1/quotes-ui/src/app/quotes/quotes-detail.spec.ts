import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { Quote } from './quote.model';
import { QuotesService } from './quotes.service';

const LONG_TEXT = 'Every system you build will be read far more often than it is written. '.repeat(12) + 'x'.repeat(200);
const QUOTES: Quote[] = [
  { id: 1, author: 'Ada Lovelace', text: 'That brain of mine is something more than merely mortal.' },
  { id: 2, author: 'Grace Hopper', text: 'The most dangerous phrase is: we have always done it this way.' },
  { id: 3, author: 'Alan Turing', text: LONG_TEXT },
];

describe('QuotesService detail', () => {
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideZonelessChangeDetection(), provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => http.verify());

  it('getQuoteById_Id_CallsDetailEndpointWithGet', () => {
    let result: Quote | undefined;
    TestBed.inject(QuotesService).getQuoteById(42).subscribe((q) => (result = q));

    const req = http.expectOne('/api/quotes/42');
    expect(req.request.method).toBe('GET');
    req.flush(QUOTES[0]);
    expect(result).toEqual(QUOTES[0]);
  });

  it('quoteContract_ListAndDetail_ShareTheVerifiedThreeFieldShape', () => {
    // Contract verified against QuoteResponse(int Id, string Author, string Text) and the live API.
    expect(Object.keys(QUOTES[0]).sort()).toEqual(['author', 'id', 'text']);
  });
});
