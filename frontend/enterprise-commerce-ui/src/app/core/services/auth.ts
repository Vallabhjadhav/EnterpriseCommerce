import { HttpClient } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { Observable, tap } from 'rxjs';

export interface AuthUser { id: string; email: string; roles: string[]; }

@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);
  private readonly token = signal<string | null>(null);
  readonly user = signal<AuthUser | null>(null);
  readonly authPanelOpen = signal(false);

  accessToken(): string | null { return this.token(); }
  isAuthenticated(): boolean { return this.token() !== null; }
  isAdmin(): boolean { return this.user()?.roles.includes('Admin') ?? false; }
  isSellerOrAdmin(): boolean { return this.isAdmin() || (this.user()?.roles.includes('Seller') ?? false); }

  login(email: string, password: string): Observable<{ accessToken: string; user: AuthUser }> {
    return this.http.post<{ accessToken: string; user: AuthUser }>('/api/auth/login', { email, password }).pipe(
      tap(result => { this.token.set(result.accessToken); this.user.set(result.user); })
    );
  }

  register(email: string, password: string, confirmPassword: string): Observable<{ id: string; email: string; roles: string[] }> {
    return this.http.post<{ id: string; email: string; roles: string[] }>('/api/auth/register', {
      email,
      password,
      confirmPassword
    });
  }

  logout(): void { this.token.set(null); this.user.set(null); }
  openAuthPanel(): void { this.authPanelOpen.set(true); }
  closeAuthPanel(): void { this.authPanelOpen.set(false); }
}
