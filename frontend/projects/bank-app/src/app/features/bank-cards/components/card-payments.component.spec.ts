import { registerLocaleData } from '@angular/common';
import localeTr from '@angular/common/locales/tr';
import { DEFAULT_CURRENCY_CODE, LOCALE_ID } from '@angular/core';
import { TestBed } from '@angular/core/testing';

import { CardPayment } from '../../../data-access/models/banking.models';
import { CardPaymentsComponent } from './card-payments.component';

registerLocaleData(localeTr);

const payment = (id: number, approved: boolean, reason: string | null = null): CardPayment => ({
  id,
  amount: 249.9,
  currencyCode: 'TRY',
  channel: 'Online',
  merchantName: `İŞYERİ ${id}`,
  approved,
  outcome: approved ? 'Approved' : 'OnlineDisabled',
  reason,
  createdAt: '2026-03-31T09:00:00Z',
});

describe('CardPaymentsComponent', () => {
  function render(payments: CardPayment[]): HTMLElement {
    TestBed.configureTestingModule({
      providers: [
        { provide: LOCALE_ID, useValue: 'tr' },
        { provide: DEFAULT_CURRENCY_CODE, useValue: 'TRY' },
      ],
    });
    const fixture = TestBed.createComponent(CardPaymentsComponent);
    fixture.componentRef.setInput('payments', payments);
    fixture.detectChanges();
    return fixture.nativeElement as HTMLElement;
  }

  it('says so when the card has not been used', () => {
    expect(render([]).textContent).toContain('henüz ödeme yapılmadı');
  });

  it('gives the reason for a refused payment and strikes its amount through', () => {
    const element = render([payment(1, true), payment(2, false, 'Kartınızda internet alışverişi kapalı.')]);

    const rows = element.querySelectorAll('li');
    expect(rows.length).toBe(2);
    expect(rows[0].textContent).not.toContain('Onaylanmadı');
    expect(rows[1].textContent).toContain('Onaylanmadı: Kartınızda internet alışverişi kapalı.');
    expect(rows[1].querySelector('.line-through')).not.toBeNull();
    expect(rows[1].textContent).toContain('İnternetten');
  });
});
