import { HttpClient } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { Observable, map } from 'rxjs';
import { apiUrl } from '../http/api-url';

// Development: relative URL, the Angular proxy forwards /api. Production: the BFF origin.
export const LOGIN_URL = apiUrl('/api/auth/login');

// Body of POST /api/auth/login (QuotesApi.Models.LoginRequest).
export interface LoginRequest {
  readonly email: string;
  readonly password: string;
}

// The login response also carries a refresh_token. This piece neither stores nor uses it, so the
// type deliberately does not name it.
interface LoginResponse {
  readonly access_token: string;
  readonly expires_in: number;
}

interface Session {
  readonly accessToken: string;
  readonly expiresAt: number; // epoch milliseconds
}

function isLoginResponse(body: unknown): body is LoginResponse {
  if (typeof body !== 'object' || body === null) {
    return false;
  }
  const candidate = body as Record<string, unknown>;
  return (
    typeof candidate['access_token'] === 'string' &&
    candidate['access_token'].length > 0 &&
    typeof candidate['expires_in'] === 'number' &&
    Number.isFinite(candidate['expires_in']) &&
    candidate['expires_in'] > 0
  );
}

// Holds the access token in memory only: never in localStorage, sessionStorage, a cookie or a log.
// A page reload signs the user out, which is the intended trade-off for this piece.
@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);

  private readonly session = signal<Session | null>(null);
  private expiryTimer: ReturnType<typeof setTimeout> | undefined;

  readonly signedIn = computed(() => this.session() !== null);
  // True after the server rejected the token (401) or it timed out, until the next sign-in or
  // sign-out. Lets the UI say "your session expired" instead of "you are signed out".
  readonly sessionExpired = signal(false);

  login(request: LoginRequest): Observable<void> {
    // Exactly the two fields the endpoint reads. The password is never kept after this call.
    const body: LoginRequest = { email: request.email, password: request.password };
    return this.http.post<unknown>(LOGIN_URL, body).pipe(
      map((response) => {
        if (!isLoginResponse(response)) {
          throw new Error('Unexpected login response');
        }
        this.start(response.access_token, response.expires_in);
      }),
    );
  }

  logout(): void {
    this.clear();
    this.sessionExpired.set(false);
  }

  // Called when the server says the token is no longer valid, or when it ran out locally.
  expireSession(): void {
    if (this.session() === null) {
      return;
    }
    this.clear();
    this.sessionExpired.set(true);
  }

  // The token for an outgoing request, or null when signed out or past its lifetime.
  accessToken(): string | null {
    const current = this.session();
    if (current === null) {
      return null;
    }
    if (Date.now() >= current.expiresAt) {
      this.expireSession();
      return null;
    }
    return current.accessToken;
  }

  private start(accessToken: string, expiresInSeconds: number): void {
    this.clear();
    const lifetimeMs = expiresInSeconds * 1000;
    this.session.set({ accessToken, expiresAt: Date.now() + lifetimeMs });
    this.sessionExpired.set(false);
    // Keeps the UI honest without waiting for a failed request. accessToken() re-checks the
    // clock as well, because browsers may delay timers in background tabs.
    this.expiryTimer = setTimeout(() => this.expireSession(), Math.min(lifetimeMs, MAX_TIMER_MS));
  }

  private clear(): void {
    if (this.expiryTimer !== undefined) {
      clearTimeout(this.expiryTimer);
      this.expiryTimer = undefined;
    }
    this.session.set(null);
  }
}

// setTimeout stores its delay in a signed 32-bit integer.
const MAX_TIMER_MS = 2_147_483_647;
