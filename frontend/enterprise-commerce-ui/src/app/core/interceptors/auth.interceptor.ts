import { HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { AuthService } from '../services/auth';

export const authInterceptor: HttpInterceptorFn = (request, next) => {
  const auth = inject(AuthService);
  const requestPath = new URL(request.url, globalThis.location?.origin ?? 'http://localhost').pathname;
  if (!requestPath.startsWith('/api/') || requestPath.includes('/api/auth/login') || requestPath.includes('/api/auth/register')) {
    return next(request);
  }
  const token = auth.accessToken();
  return token ? next(request.clone({ setHeaders: { Authorization: `Bearer ${token}` } })) : next(request);
};
