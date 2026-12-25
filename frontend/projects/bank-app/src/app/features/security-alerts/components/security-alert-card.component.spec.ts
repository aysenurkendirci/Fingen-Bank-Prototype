import { registerLocaleData } from '@angular/common';
import localeTr from '@angular/common/locales/tr';
import { DEFAULT_CURRENCY_CODE, LOCALE_ID } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';

import { SecurityAlert, SecurityAlertAnswer } from '../../../data-access/models/security-alert.models';
import { SecurityAlertCardComponent } from './security-alert-card.component';

registerLocaleData(localeTr);

const alert = (changes: Partial<SecurityAlert> = {}): SecurityAlert => ({
  id: 7,
  flaggedAt: '2026-03-31T09:01:00Z',
  reasons: ['Daha önce hiç para göndermediğiniz bir hesaba yüksek tutarlı ilk ödeme yapıldı.'],
  amount: 15000,
  currencyCode: 'TRY',
  counterparty: 'Test Kullanıcı',
  counterpartyIban: 'TR330006100519786457841326',
  description: 'Kira',
  paidAt: '2026-03-31T09:00:00Z',
  cardPayment: false,
  status: 'Open',
  answeredAt: null,
  ...changes,
});

describe('SecurityAlertCardComponent', () => {
  function render(value: SecurityAlert): { fixture: ComponentFixture<SecurityAlertCardComponent>; answers: SecurityAlertAnswer[] } {
    TestBed.configureTestingModule({
      providers: [
        { provide: LOCALE_ID, useValue: 'tr' },
        { provide: DEFAULT_CURRENCY_CODE, useValue: 'TRY' },
      ],
    });
    const fixture = TestBed.createComponent(SecurityAlertCardComponent);
    const answers: SecurityAlertAnswer[] = [];
    fixture.componentInstance.answer.subscribe((a) => answers.push(a));
    fixture.componentRef.setInput('alert', value);
    fixture.detectChanges();
    return { fixture, answers };
  }

  function button(fixture: ComponentFixture<unknown>, text: string): HTMLButtonElement {
    const found = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('button')).find((b) => b.textContent?.includes(text));
    if (!found) throw new Error(`No button "${text}"`);
    return found;
  }

  it('shows who was paid, how much and why it stood out', () => {
    const text = (render(alert()).fixture.nativeElement as HTMLElement).textContent ?? '';

    expect(text).toContain('Test Kullanıcı');
    expect(text).toContain('15.000,00');
    expect(text).toContain('ilk ödeme');
    expect(text).toContain('Yanıt bekliyor');
  });

  it('reports a payment as not the customer’s at once', () => {
    const { fixture, answers } = render(alert());

    button(fixture, 'ben yapmadım').click();

    expect(answers).toEqual([{ answer: 'NotMine' }]);
  });

  it('asks for the password before a payment is confirmed as the customer’s', async () => {
    const { fixture, answers } = render(alert());

    button(fixture, 'bana ait').click();
    fixture.detectChanges();
    await fixture.whenStable();
    expect(button(fixture, 'Onayla').disabled).toBe(true);

    const element = fixture.nativeElement as HTMLElement;
    const input = element.querySelector<HTMLInputElement>('input[type="password"]')!;
    input.value = 'P@ssw0rd!2026';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(button(fixture, 'Onayla').disabled).toBe(false);

    element.querySelector('form')!.dispatchEvent(new Event('submit'));

    expect(answers).toEqual([{ answer: 'Mine', password: 'P@ssw0rd!2026' }]);
  });

  it('offers no answer once one was given', () => {
    const { fixture } = render(alert({ status: 'Mine', answeredAt: '2026-03-31T10:00:00Z' }));
    const element = fixture.nativeElement as HTMLElement;

    expect(element.querySelectorAll('button').length).toBe(0);
    expect(element.textContent).toContain('Sizin işleminiz');
  });

  it('names the merchant of a card payment and shows no account number', () => {
    const element = render(alert({ cardPayment: true, counterparty: 'MARKET A.Ş.', counterpartyIban: null })).fixture.nativeElement as HTMLElement;

    expect(element.textContent).toContain('Kartla ödeme');
    expect(element.textContent).toContain('MARKET A.Ş.');
    expect(element.textContent).not.toContain('TR33');
  });
});
