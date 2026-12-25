import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { apiUrl } from '../http/api-url';
import { CreateQuoteRequest, Quote, QuoteDetail } from './quote.model';

// Development: relative URL (proxy). Production: the BFF origin.
const QUOTES_URL = apiUrl('/api/quotes');

@Injectable({ providedIn: 'root' })
export class QuotesService {
  private readonly http = inject(HttpClient);

  getQuotes(page: number, size: number): Observable<Quote[]> {
    const params = new HttpParams().set('page', page).set('size', size);
    return this.http.get<Quote[]>(QUOTES_URL, { params });
  }

  getQuoteById(id: number): Observable<QuoteDetail> {
    return this.http.get<QuoteDetail>(`${QUOTES_URL}/${id}`);
  }

  // POST /api/quotes. Requires a bearer token (added by the auth interceptor). Not idempotent and
  // never retried here: the caller decides whether to submit again.
  createQuote(request: CreateQuoteRequest): Observable<Quote> {
    const body: CreateQuoteRequest = { author: request.author, text: request.text };
    return this.http.post<Quote>(QUOTES_URL, body);
  }
}
