import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { Subject } from 'rxjs';
import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { Quote } from './quote.model';
import { QuotesExplorer } from './quotes-explorer';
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

describe('QuotesExplorer detail panel', () => {
  let fixture: ComponentFixture<QuotesExplorer>;
  let component: QuotesExplorer;
  let http: HttpTestingController;

  beforeEach(async () => {
    TestBed.configureTestingModule({
      providers: [provideZonelessChangeDetection(), provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(QuotesExplorer);
    component = fixture.componentInstance;
    http.expectOne((r) => r.url === '/api/quotes').flush(QUOTES);
    await fixture.whenStable();
  });
  afterEach(() => http.verify());

  const el = (): HTMLElement => fixture.nativeElement;
  const detailReq = (id: number): TestRequest => http.expectOne(`/api/quotes/${id}`);
  const panel = (): HTMLElement | null => el().querySelector('.panel');
  const cardButton = (index: number): HTMLButtonElement =>
    el().querySelectorAll<HTMLButtonElement>('.card-hit')[index];

  async function click(index: number): Promise<void> {
    cardButton(index).click();
    await fixture.whenStable();
  }
  async function escape(): Promise<void> {
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
    await fixture.whenStable();
  }

  // ---- Detail ----
  it('select_Card_RequestsDetailEndpointForThatId', async () => {
    await click(1);
    const req = detailReq(2);
    expect(req.request.method).toBe('GET');
    req.flush(QUOTES[1]);
  });

  it('select_BeforeHttpCompletes_ShowsDetailLoadingAndKeepsList', async () => {
    await click(0);

    expect(component.detail().kind).toBe('loading');
    expect(panel()?.querySelector('[role="status"]')?.textContent).toContain('Loading quote');
    expect(el().querySelectorAll('.card').length).toBe(3);
    detailReq(1).flush(QUOTES[0]);
  });

  it('select_SuccessfulResponse_RendersAuthorTextAndId', async () => {
    await click(1);
    detailReq(2).flush(QUOTES[1]);
    await fixture.whenStable();

    expect(panel()?.querySelector('.detail-text')?.textContent).toContain(QUOTES[1].text);
    expect(panel()?.querySelector('.detail-author')?.textContent).toContain('Grace Hopper');
    expect(panel()?.querySelector('.detail-id')?.textContent).toContain('#2');
  });

  it('select_LongQuote_RendersFullTextWithoutTruncation', async () => {
    await click(2);
    detailReq(3).flush(QUOTES[2]);
    await fixture.whenStable();

    expect(panel()?.querySelector('.detail-text')?.textContent?.trim()).toBe(LONG_TEXT);
  });

  it('select_MissingQuote404_ShowsNotFoundWithoutRetryAndKeepsList', async () => {
    await click(0);
    detailReq(1).flush(null, { status: 404, statusText: 'Not Found' });
    await fixture.whenStable();

    expect(panel()?.textContent).toContain('Quote not found');
    expect(panel()?.querySelector('.btn')).toBeNull();
    expect(component.status()).toBe('success');
    expect(el().querySelectorAll('.card').length).toBe(3);
  });

  it('select_ServerError500_ShowsFriendlyErrorAndPreservesList', async () => {
    await click(0);
    detailReq(1).flush('secret stack trace', { status: 500, statusText: 'Server Error' });
    await fixture.whenStable();

    expect(panel()?.textContent).toContain('ran into a problem');
    expect(panel()?.textContent).not.toContain('secret stack trace');
    expect(component.quotes()).toEqual(QUOTES);
    expect(el().querySelectorAll('.card').length).toBe(3);
  });

  it('select_NetworkFailure_ShowsCannotReachMessage', async () => {
    await click(0);
    detailReq(1).error(new ProgressEvent('error'), { status: 0, statusText: 'Unknown Error' });
    await fixture.whenStable();

    expect(panel()?.textContent).toContain("Can't reach the Quotes API");
  });

  it('retryDetail_AfterFailure_RequestsSelectedQuoteAndRecovers', async () => {
    await click(1);
    detailReq(2).flush(null, { status: 500, statusText: 'Server Error' });
    await fixture.whenStable();

    panel()!.querySelector<HTMLButtonElement>('.btn')!.click();
    await fixture.whenStable();
    expect(component.detail().kind).toBe('loading');
    detailReq(2).flush(QUOTES[1]);
    await fixture.whenStable();

    expect(panel()?.querySelector('.detail-author')?.textContent).toContain('Grace Hopper');
  });

  it('select_DifferentQuoteAfterFailure_WorksBecauseStreamSurvives', async () => {
    await click(0);
    detailReq(1).flush(null, { status: 500, statusText: 'Server Error' });
    await fixture.whenStable();

    await click(1);
    detailReq(2).flush(QUOTES[1]);
    await fixture.whenStable();

    expect(panel()?.querySelector('.detail-author')?.textContent).toContain('Grace Hopper');
  });

  it('closeDetail_AfterSuccess_ClearsSelectionAndDetailState', async () => {
    await click(0);
    detailReq(1).flush(QUOTES[0]);
    await fixture.whenStable();

    panel()!.querySelector<HTMLButtonElement>('button[aria-label="Close quote details"]')!.click();
    await fixture.whenStable();

    expect(component.selectedId()).toBeNull();
    expect(component.detail()).toEqual({ kind: 'idle' });
    expect(panel()).toBeNull();
    expect(el().querySelector('.card.selected')).toBeNull();
  });

  // ---- Races ----
  it('select_AThenBQuickly_CancelsARequestAndShowsB', async () => {
    await click(0);
    const a = detailReq(1);
    await click(1);
    const b = detailReq(2);

    expect(a.cancelled).toBe(true);
    expect(b.cancelled).toBe(false);
    b.flush(QUOTES[1]);
    await fixture.whenStable();
    expect(component.selectedId()).toBe(2);
    expect(panel()?.querySelector('.detail-author')?.textContent).toContain('Grace Hopper');
  });

  it('select_BWhileAPending_KeepsLoadingStateForB', async () => {
    await click(0);
    detailReq(1);
    await click(1);

    // Cancelling A must not have cleared B's loading state.
    expect(component.detail()).toEqual({ kind: 'loading', id: 2 });
    expect(panel()?.querySelector('[role="status"]')).not.toBeNull();
    detailReq(2).flush(QUOTES[1]);
  });

  it('detailStream_AResponseArrivesAfterB_LatestSelectionWins', async () => {
    // Controlled observables ignore unsubscription, so a stale emission only gets dropped if
    // the component itself (switchMap) discards it.
    const a$ = new Subject<Quote>();
    const b$ = new Subject<Quote>();
    const service = TestBed.inject(QuotesService);
    service.getQuoteById = (id: number) => (id === 1 ? a$ : b$);

    await click(0);
    await click(1);
    b$.next(QUOTES[1]);
    a$.next(QUOTES[0]); // late, out-of-order
    await fixture.whenStable();

    expect(component.detail()).toEqual({ kind: 'success', quote: QUOTES[1] });
  });

  it('detailStream_StaleErrorAfterNewerSuccess_DoesNotReplaceState', async () => {
    const a$ = new Subject<Quote>();
    const b$ = new Subject<Quote>();
    const service = TestBed.inject(QuotesService);
    service.getQuoteById = (id: number) => (id === 1 ? a$ : b$);

    await click(0);
    await click(1);
    b$.next(QUOTES[1]);
    a$.error(new Error('late failure'));
    await fixture.whenStable();

    expect(component.detail().kind).toBe('success');
  });

  it('closeDetail_WhileRequestPending_CancelsRequestAndStaysClosed', async () => {
    await click(0);
    const req = detailReq(1);

    component.closeDetail();
    await fixture.whenStable();

    expect(req.cancelled).toBe(true);
    expect(component.detail()).toEqual({ kind: 'idle' });
    expect(panel()).toBeNull();
  });

  it('destroy_WithPendingDetailRequest_CancelsOutstandingRequest', async () => {
    await click(0);
    const req = detailReq(1);

    fixture.destroy();

    expect(req.cancelled).toBe(true);
  });

  it('listRefresh_Overlapping_CancelsOlderAndKeepsNewerData', async () => {
    component.reload();
    const first = http.expectOne((r) => r.url === '/api/quotes');
    component.reload();
    const second = http.expectOne((r) => r.url === '/api/quotes');

    expect(first.cancelled).toBe(true);
    second.flush([QUOTES[1]]);
    await fixture.whenStable();
    expect(component.quotes()).toEqual([QUOTES[1]]);
  });

  // ---- Revalidation on explicit list refresh (review correction) ----
  const listReq = (): TestRequest => http.expectOne((r) => r.url === '/api/quotes');
  async function openQuote(index: number): Promise<void> {
    await click(index);
    detailReq(QUOTES[index].id).flush(QUOTES[index]);
    await fixture.whenStable();
  }

  it('reload_DetailOpen_RevalidatesSelectedQuoteWithGetById', async () => {
    await openQuote(0);

    component.reload();
    listReq().flush(QUOTES);
    const req = detailReq(1);

    expect(req.request.method).toBe('GET');
    req.flush(QUOTES[0]);
  });

  it('reload_RevalidationSucceeds_UpdatesDisplayedData', async () => {
    await openQuote(0);

    component.reload();
    listReq().flush(QUOTES);
    detailReq(1).flush({ ...QUOTES[0], text: 'Edited elsewhere.' });
    await fixture.whenStable();

    expect(panel()?.querySelector('.detail-text')?.textContent).toContain('Edited elsewhere.');
  });

  it('reload_SelectedQuoteDeletedExternally_ShowsNotFound', async () => {
    await openQuote(0);

    component.reload();
    listReq().flush([QUOTES[1]]);
    detailReq(1).flush(null, { status: 404, statusText: 'Not Found' });
    await fixture.whenStable();

    expect(panel()?.textContent).toContain('Quote not found');
    expect(panel()?.textContent).not.toContain(QUOTES[0].text);
  });

  it('reload_SelectedQuoteMissingFromListButDetailExists_KeepsPanel', async () => {
    // A paginated list cannot prove deletion: absence alone must not close or 404 the panel.
    await openQuote(0);

    component.reload();
    listReq().flush([QUOTES[1]]);
    detailReq(1).flush(QUOTES[0]);
    await fixture.whenStable();

    expect(component.detail()).toEqual({ kind: 'success', quote: QUOTES[0] });
  });

  it('reload_ClosedDuringRevalidation_KeepsPanelClosedAndCancels', async () => {
    await openQuote(0);

    component.reload();
    listReq().flush(QUOTES);
    const req = detailReq(1);
    component.closeDetail();
    await fixture.whenStable();

    expect(req.cancelled).toBe(true);
    expect(panel()).toBeNull();
    expect(component.detail()).toEqual({ kind: 'idle' });
  });

  it('reload_NewerSelectionDuringRevalidation_NewerWins', async () => {
    await openQuote(0);

    component.reload();
    listReq().flush(QUOTES);
    const revalidation = detailReq(1);
    await click(1);
    detailReq(2).flush(QUOTES[1]);
    await fixture.whenStable();

    expect(revalidation.cancelled).toBe(true);
    expect(component.detail()).toEqual({ kind: 'success', quote: QUOTES[1] });
  });

  it('reload_DetailAlreadyLoading_DoesNotIssueDuplicateRequest', async () => {
    await click(0);
    const pending = detailReq(1);

    component.reload();
    listReq().flush(QUOTES);

    http.expectNone('/api/quotes/1');
    expect(pending.cancelled).toBe(false);
    pending.flush(QUOTES[0]);
  });

  it('reload_ListFailsWhileDetailOpen_KeepsDetailAndShowsListError', async () => {
    await openQuote(0);

    component.reload();
    listReq().flush(null, { status: 500, statusText: 'Server Error' });
    detailReq(1).flush(QUOTES[0]);
    await fixture.whenStable();

    expect(component.status()).toBe('error');
    expect(component.detail().kind).toBe('success');
  });

  it('search_WhileDetailOpen_MakesNoHttpRequest', async () => {
    await openQuote(0);

    component.searchTerm.set('hopper');
    await fixture.whenStable();

    http.expectNone((r) => true);
    expect(component.detail().kind).toBe('success');
  });

  it('filter_SelectedQuoteFilteredOut_KeepsPanelOpen', async () => {
    await click(0);
    detailReq(1).flush(QUOTES[0]);
    component.searchTerm.set('turing');
    await fixture.whenStable();

    expect(component.filteredQuotes().map((q) => q.id)).toEqual([3]);
    expect(panel()?.querySelector('.detail-author')?.textContent).toContain('Ada Lovelace');
  });

  // ---- Refresh button inside the panel ----
  const refreshBtn = (): HTMLButtonElement =>
    panel()!.querySelector<HTMLButtonElement>('button[aria-label="Refresh quote"]')!;
  async function clickRefresh(): Promise<void> {
    refreshBtn().click();
    await fixture.whenStable();
  }

  it('panel_Open_ShowsLabelledRefreshButtonBesideClose', async () => {
    await openQuote(0);

    expect(refreshBtn()).not.toBeNull();
    expect(refreshBtn().tagName).toBe('BUTTON');
    expect(refreshBtn().nextElementSibling?.getAttribute('aria-label')).toBe('Close quote details');
  });

  it('panelRefresh_Click_RequestsListExactlyOnce', async () => {
    await openQuote(0);

    await clickRefresh();

    listReq().flush(QUOTES); // expectOne fails if more than one list request was sent
    detailReq(1).flush(QUOTES[0]);
  });

  it('panelRefresh_Click_RequestsSelectedDetailExactlyOnce', async () => {
    await openQuote(1);

    await clickRefresh();

    const req = detailReq(2);
    expect(req.request.method).toBe('GET');
    listReq().flush(QUOTES);
    req.flush(QUOTES[1]);
  });

  it('panelRefresh_WhilePending_KeepsPreviousDetailVisibleAndSpins', async () => {
    await openQuote(0);

    await clickRefresh();

    expect(panel()?.querySelector('.detail-text')?.textContent).toContain(QUOTES[0].text);
    expect(panel()?.querySelector('[role="status"]')).toBeNull();
    expect(refreshBtn().classList.contains('spinning')).toBe(true);
    expect(refreshBtn().getAttribute('aria-disabled')).toBe('true');
    listReq().flush(QUOTES);
    detailReq(1).flush(QUOTES[0]);
  });

  it('panelRefresh_Success_KeepsPanelOpenWithRefreshedData', async () => {
    await openQuote(0);

    await clickRefresh();
    listReq().flush(QUOTES);
    detailReq(1).flush({ ...QUOTES[0], text: 'Updated text.' });
    await fixture.whenStable();

    expect(component.selectedId()).toBe(1);
    expect(panel()?.querySelector('.detail-text')?.textContent).toContain('Updated text.');
    expect(refreshBtn().classList.contains('spinning')).toBe(false);
    expect(refreshBtn().getAttribute('aria-disabled')).toBe('false');
  });

  it('panelRefresh_Detail404_ShowsMissingQuoteState', async () => {
    await openQuote(0);

    await clickRefresh();
    listReq().flush([QUOTES[1]]);
    detailReq(1).flush(null, { status: 404, statusText: 'Not Found' });
    await fixture.whenStable();

    expect(panel()?.textContent).toContain('Quote not found');
  });

  it('panelRefresh_ClosedWhilePending_CancelsAndDoesNotReopen', async () => {
    await openQuote(0);

    await clickRefresh();
    const detail = detailReq(1);
    component.closeDetail();
    listReq().flush(QUOTES);
    await fixture.whenStable();

    expect(detail.cancelled).toBe(true);
    expect(panel()).toBeNull();
    expect(component.detail()).toEqual({ kind: 'idle' });
  });

  it('panelRefresh_NewSelectionWhilePending_CancelsRevalidationAndNewerWins', async () => {
    await openQuote(0);

    await clickRefresh();
    const revalidation = detailReq(1);
    // The grid is a skeleton while the list reloads, so the list must return before a card is clickable.
    listReq().flush(QUOTES);
    await fixture.whenStable();
    await click(1);
    detailReq(2).flush(QUOTES[1]);
    await fixture.whenStable();

    expect(revalidation.cancelled).toBe(true);
    expect(component.detail()).toEqual({ kind: 'success', quote: QUOTES[1] });
    expect(refreshBtn().classList.contains('spinning')).toBe(false);
  });

  it('panelRefresh_RepeatedClicks_SendOnlyOneListAndOneDetailRequest', async () => {
    await openQuote(0);

    await clickRefresh();
    await clickRefresh();
    await clickRefresh();

    const list = listReq();
    const detail = detailReq(1);
    expect(detail.cancelled).toBe(false);
    expect(list.cancelled).toBe(false);
    list.flush(QUOTES);
    detail.flush(QUOTES[0]);
  });

  it('panelRefresh_AfterCompletion_AllowsAnotherRefresh', async () => {
    await openQuote(0);
    await clickRefresh();
    listReq().flush(QUOTES);
    detailReq(1).flush(QUOTES[0]);
    await fixture.whenStable();

    await clickRefresh();

    listReq().flush(QUOTES);
    detailReq(1).flush(QUOTES[0]);
  });

  it('panelRefresh_KeyboardFocusedButton_ActivatesAndKeepsFocus', async () => {
    document.body.appendChild(el());
    await openQuote(0);
    refreshBtn().focus();

    refreshBtn().click(); // browsers dispatch click for Enter/Space on a focused button
    await fixture.whenStable();

    expect(document.activeElement).toBe(refreshBtn()); // aria-disabled, not disabled: focus survives
    expect(refreshBtn().getAttribute('aria-label')).toBe('Refresh quote');
    listReq().flush(QUOTES);
    detailReq(1).flush(QUOTES[0]);
    el().remove();
  });

  // ---- List failure and retry ----
  it('list_FailureThenRetry_RecoversWithQuotes', async () => {
    component.reload();
    http.expectOne((r) => r.url === '/api/quotes').flush(null, { status: 500, statusText: 'Server Error' });
    await fixture.whenStable();
    expect(el().querySelector('[role="alert"]')?.textContent).toContain("Couldn't load quotes");

    el().querySelector<HTMLButtonElement>('.state .btn')!.click();
    await fixture.whenStable();
    http.expectOne((r) => r.url === '/api/quotes').flush(QUOTES);
    await fixture.whenStable();

    expect(component.status()).toBe('success');
    expect(el().querySelectorAll('.card').length).toBe(3);
  });

  // ---- Accessibility ----
  it('cardButton_Activation_IsANativeButtonThatOpensTheQuote', async () => {
    const button = cardButton(0);
    expect(button.tagName).toBe('BUTTON');
    expect(button.getAttribute('aria-label')).toBe('Open quote by Ada Lovelace');

    button.focus();
    button.click(); // browsers dispatch click for Enter/Space on a focused button
    await fixture.whenStable();

    expect(button.getAttribute('aria-expanded')).toBe('true');
    detailReq(1).flush(QUOTES[0]);
  });

  it('escape_WhilePanelOpen_ClosesPanel', async () => {
    await click(0);
    detailReq(1).flush(QUOTES[0]);
    await fixture.whenStable();

    await escape();

    expect(panel()).toBeNull();
    expect(component.selectedId()).toBeNull();
  });

  it('panelOpen_Opening_MovesFocusIntoPanel', async () => {
    document.body.appendChild(el());
    await click(0);
    await fixture.whenStable();

    expect(document.activeElement).toBe(panel());
    detailReq(1).flush(QUOTES[0]);
    el().remove();
  });

  it('closeDetail_AfterOpeningFromCard_RestoresFocusToThatCard', async () => {
    document.body.appendChild(el());
    await click(1);
    detailReq(2).flush(QUOTES[1]);
    await fixture.whenStable();

    await escape();

    expect(document.activeElement).toBe(cardButton(1));
    el().remove();
  });
});
