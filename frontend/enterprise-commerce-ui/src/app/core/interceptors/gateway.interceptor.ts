import { HttpInterceptorFn } from '@angular/common/http';
import { environment } from '../../../environments/environment';

export const gatewayInterceptor: HttpInterceptorFn = (request, next) => {
  if (!environment.gatewayUrl) {
    return next(request);
  }

  const isGatewayRoute =
    request.url.startsWith('/api/') ||
    request.url.startsWith('/.well-known/') ||
    request.url.startsWith('/connect/');

  return isGatewayRoute
    ? next(request.clone({ url: `${environment.gatewayUrl}${request.url}` }))
    : next(request);
};
