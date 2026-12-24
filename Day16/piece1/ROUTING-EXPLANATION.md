# Routing, guards and view transitions: explanation (Thanglish)

Learning document for Kavin. Code, file names and formal definitions stay in English; the explanation is in simple
Thanglish. Read it with the code open: `Day13/piece1/quotes-ui/src/app/`.

## 1. Enna implement pannom, ethukku?

Munnadi app-la ore page (`QuotesExplorer`) irundhuchu; quote click panna side panel open aagum, URL maaradhu. Adhula
3 problem: (1) oru quote-ku link share panna mudiyadhu, (2) refresh panna panel poidum, (3) Back button vera maadhiri
behave pannum. Router vechu ippo ovvoru screen-kum oru **URL** irukku:

| URL | Enna kaattum |
|---|---|
| `/quotes` | public list |
| `/quotes/5` | quote #5 detail (sign-in venum, client-side) |
| `/login` | sign-in page |
| vera ethaavadhu | friendly "Page not found" |

## 2. Internally eppadi work aagudhu?

1. `provideRouter(routes, ...)` (`app.config.ts`) router-a DI-la register pannum. `app.ts` la `<router-outlet />` irukku;
   URL match aana component adhukulla render aagum.
2. **Lazy loading**: `loadComponent: () => import('./quotes/quote-detail-page').then(m => m.QuoteDetailPage)`. `import()`
   oru *dynamic import*; build time-la bundler adha separate **chunk** file-a pannum. User andha route-ku pona appo dhaan
   browser andha file-a download pannum. Result: initial bundle 311.95 kB -> 278.74 kB (measured).
3. **Guard** (`auth.guard.ts`): `canActivate` route activate aaga munnadi run aagum. `true` return panna route open;
   `UrlTree` return panna router andha URL-ku redirect pannum. Guard fail aana **chunk-um download aagadhu** (guard first,
   `loadComponent` appuram) - adha `app.routes.spec.ts` la `detailChunkLoads` spy vechu test pannirukken.
4. **Expired token**: guard `auth.accessToken()` use pannudhu, `signedIn()` illa. `accessToken()` clock-a check pannum,
   `signedIn()` timer-a nambum. Background tab-la timer late aagalaam, adhanaala clock check dhaan safe.
5. **returnUrl**: guard `/login?returnUrl=/quotes/5` ku anuppum. Login success aana appuram `sanitizeReturnUrl` run aagum.
   Ithu *open redirect* attack-a thadukkum: `?returnUrl=https://evil.example` or `//evil.example` vandhaalum `/quotes`
   ku dhaan pogum. `replaceUrl: true` - Back button login page-ku thirumba kootittu pogadhu.
6. **Detail page** (`quote-detail-page.ts`): `ActivatedRoute.paramMap` oru Observable. `/quotes/1` -> `/quotes/2` pona
   same component *reuse* aagum (rebuild aagadhu), adhanaala `paramMap` dhaan re-emit aagum. Adha `switchMap` kooda
   `getQuoteById` ku map pannirukken: **switchMap** pazhaya request-a unsubscribe pannum = HTTP cancel. Adhanaala slow
   old response, new data-va overwrite panna mudiyadhu (race condition fix).
7. **ID validation** (`quote-id.ts`): backend `int` + route `{id:int}`. So `1..2147483647` mattum valid. `abc`, `0`, `-1`,
   `1.5`, `007`, `1e3`, `2147483648` ellam HTTP request illaama "invalid link" state kaattum.
8. **Error types**: 404 -> "Quote not found" (retry button illa, retry panni payan illa). Network/5xx -> "Try again"
   button. Day 15 retry interceptor transient GET failures-a already retry pannidum; nadula user-a vera quote-ku
   poitaa switchMap andha retry timer-a kooda cancel pannum (test irukku).
9. **View transitions**: `withViewTransitions()` ovvoru navigation-a `document.startViewTransition()` kulla podum.
   Browser munnadi screenshot edukkum, DOM maatha, appuram animate pannum. List card-um detail card-um same
   `view-transition-name: quote-<id>` vechirukku, adhanaala browser oru element morph aagura maadhiri kaattum.
   `prefers-reduced-motion` irundha `onViewTransitionCreated` la `skipTransition()` + CSS la animation off.
   Support illaadha browser-la `startViewTransition` illa -> Angular normal-a navigate pannum.
10. **List state**: list component Back-la thirumba create aagum. Adhanaala `QuotesListState` (root service) search term
    + last list-a vechirukku; thirumba vandhaa udane kaattum, background-la revalidate pannum.

## 3. Alternatives

* `canMatch` instead of `canActivate`: route-a match aagave vidaadhu; chunk-um load aagadhu. Namma case-la
  redirect + returnUrl vendum, so `canActivate` simple.
* `RedirectCommand` vs `UrlTree`: rendum redirect dhaan; `RedirectCommand` extra navigation options tharum. Namakku
  vendiyadhu illa, so `UrlTree`.
* `withComponentInputBinding()` (route param -> `input()`): short, aana brief `ActivatedRoute` kettudhu; rendum work aagum.
* Route `resolve` la quote-a load pannalaam: page switch aagum munnadi data varum, aana loading/error UI control kammi.
* Token-a localStorage-la vechaa refresh survive aagum, aana XSS risk; Day 14/15 decision memory-only, naan maathala.
* Preloading (`PreloadAllModules`): protected chunk anonymous user-kum download aagum, so use pannala.

## 4. Enna break aagum?

* Guard-a UI security-nu nenaikkadheenga: backend `GET /api/quotes/{id}` **anonymous**. Browser code-a yaarum modify
  panni API-a nerla call pannalaam. Real protection backend authorization dhaan.
* Refresh = sign-out (memory token). `/quotes/5` refresh panna login-ku povum.
* `view-transition-name` duplicate aana transition abort aagum.
* `parseQuoteId` / `sanitizeReturnUrl` weaken pannaa security + correctness pogum (mutation tests adha pidikkum).
* Review-la oru gap kandupidichom: detail page response-oda `id`-a request pannina id-kooda compare pannala. Ippo
  `/quotes/2`-ku `{id:1}` vandhaa quote kaattaama friendly error kaattum (404 illa, auto-retry illa). Real API sariyaana
  id thaan tharudhu; idhu oru **untested assumption**, live backend bug illa.
* `routerLinkActive` default prefix match: `/quotes/1`-layum "Quotes" link `aria-current="page"` aagum. Exact match
  vechu fix pannom (query string/fragment ignore).

## 5. Tests eppadi verify pannudhu?

* `quote-id.spec`, `return-url.spec`: input table (valid/invalid).
* `auth.guard.spec`: real router-kooda signed-in, anonymous, expired, just-before-expiry, after sign-out.
* `quote-detail-page.spec`: exact URL, invalid ids = 0 requests, 404, param change, stale success/error ignored,
  cancel on destroy, production interceptor chain.
* `app.routes.spec`: real route table: redirect, public list, guard + lazy chunk gating, login return, unsafe returnUrl,
  unknown routes, list state on Back.
* Mutation checks: guard-a `true` aakki, `signedIn()` use pannaa, range check remove pannaa, regex loosen pannaa,
  `switchMap` -> `mergeMap`, returnUrl sanitizer remove pannaa - ellam tests fail aachu (VERIFICATION.md).

* Review fixes tests: `app.spec` (active link on list vs detail, query string), `quote-detail-page.spec` (`contract_*`:
  matching id, mismatch, wrong content never rendered, not 404, no auto retry, retry recovers).

## 6. Senior developer eppadi review pannuvaanga?

* "Guard UX-nu clear-a sollirukkaanga; backend gap report pannirukkaanga" - good.
* Race conditions `switchMap` + tests-la cover. Error mapping Day 15 `toApiError` reuse.
* Check pannuvaanga: focus management, `returnUrl` open-redirect, lazy chunk boundary, no preloading, test count change
  explanation (45 removed panel tests - ennenna, edhukku).
* Question: "Why not make the API require auth on GET?" - product decision, backend change, out of scope.

## 7. Interview questions (with short answers)

1. **Difference between `canActivate` and `canMatch`?** `canActivate` runs after the route matched and decides whether to
   activate it; `canMatch` decides whether the route matches at all (so lazy chunk and later routes are skipped).
2. **Why does a lazy route's chunk not load when the guard rejects?** Guards run before `loadComponent` resolves the
   component, so the dynamic `import()` is never called.
3. **How do you prevent stale responses when the route param changes?** Put the HTTP call inside `switchMap` on
   `paramMap`; it unsubscribes (cancels) the previous inner observable, so only the latest id can write state.
4. **Why read `:id` from `paramMap` and not `snapshot`?** Angular reuses the component when only the param changes; the
   snapshot is taken once, `paramMap` emits on every change.
5. **What is an open redirect and how is `returnUrl` protected?** Redirecting to an attacker-chosen URL after login. Accept
   only same-origin absolute paths: starts with `/`, not `//`, no backslash/control characters, parses to the same
   origin, and is not `/login`; otherwise use a default.
6. **Is a client-side guard a security control?** No. Client code can be bypassed; authorization must be enforced by the
   API. The guard only improves navigation UX.
7. **What does `withViewTransitions()` do and how does it degrade?** Wraps navigations in `document.startViewTransition()`.
   Where the API is missing, the router navigates normally; reduced-motion users get the transition skipped.
8. **Why must `view-transition-name` be unique?** Two elements with the same name in one snapshot make the browser abort
   the transition.
9. **Why use `accessToken()` rather than a `signedIn` signal in the guard?** The signal depends on a timer that browsers
   can delay; `accessToken()` compares the expiry with the clock at the moment of navigation.
10. **Why was a login test the one that found a bug?** Error messages were matched on `HttpErrorResponse`, but the error
    interceptor turns it into `ApiError`; only a test with the real interceptor chain saw the real shape.
11. **A response comes back 200 but with a different `id` than the URL asked for. What should the page do?** Treat it as a
    contract violation: do not render the data, show a friendly error with a manual retry, do not call it a 404 (the
    resource was not "missing"), and do not retry automatically (the server answered successfully, so repeating the same
    request would likely return the same thing). Keep technical detail out of the UI.
12. **Why did `routerLinkActive` mark "Quotes" as current on `/quotes/1`?** By default it matches a URL prefix, so the
    parent path is active for child paths. Use `routerLinkActiveOptions` with exact path matching (and ignore the query
    string and fragment if the list page can carry them).
