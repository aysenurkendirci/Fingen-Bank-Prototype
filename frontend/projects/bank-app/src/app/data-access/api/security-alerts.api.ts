import { Injectable } from '@angular/core';
import { Observable } from 'rxjs';

import { SecurityAlert, SecurityAlertAnswer } from '../models/security-alert.models';
import { BaseApi } from './base-api';

/** Payments the fraud screening flagged, and the customer's answer to each. */
@Injectable({ providedIn: 'root' })
export class SecurityAlertsApi extends BaseApi {
  protected readonly root = '/api/security-alerts';

  list(): Observable<SecurityAlert[]> {
    return this.http.get<SecurityAlert[]>(this.url());
  }

  /** "It was me" needs the password; "it was not me" stops the cards and ends every session. */
  answer(id: number, answer: SecurityAlertAnswer): Observable<SecurityAlert> {
    return this.http.post<SecurityAlert>(this.url(`/${id}/answer`), answer);
  }
}
