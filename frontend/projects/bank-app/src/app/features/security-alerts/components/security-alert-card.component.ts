import { CurrencyPipe, DatePipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';

import { formatIban } from '../../../core/util/iban';
import { SecurityAlert, SecurityAlertAnswer, SecurityAlertStatus } from '../../../data-access/models/security-alert.models';

const STATUS: Record<SecurityAlertStatus, { text: string; tone: string }> = {
  Open: { text: 'Yanıt bekliyor', tone: 'bg-brand-tint text-brand' },
  Mine: { text: 'Sizin işleminiz', tone: 'bg-positive-tint text-positive' },
  NotMine: { text: 'Bildirildi', tone: 'bg-danger-tint text-danger' },
};

/** One flagged payment: what it was, why it stood out, and the customer's answer. */
@Component({
  selector: 'app-security-alert-card',
  imports: [CurrencyPipe, DatePipe, FormsModule],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'panel block' },
  template: `
    <div class="flex flex-wrap items-start justify-between gap-3">
      <div class="min-w-0">
        <p class="text-xs text-ink-faint">{{ alert().cardPayment ? 'Kartla ödeme' : 'Para transferi' }}</p>
        <h3 class="section-title">{{ alert().counterparty ?? 'Arşivlenmiş işlem' }}</h3>
        @if (alert().counterpartyIban; as iban) {
          <p class="text-xs text-ink-faint mt-0.5">{{ printed(iban) }}</p>
        }
      </div>
      <span class="badge" [class]="status().tone">{{ status().text }}</span>
    </div>

    @if (alert().amount !== null) {
      <p class="mt-4 text-2xl font-semibold tracking-[-0.02em] tabular-nums">
        {{ alert().amount | currency: alert().currencyCode ?? 'TRY' : 'symbol-narrow' }}
      </p>
    }
    <p class="text-sm text-ink-soft">
      {{ alert().paidAt ?? alert().flaggedAt | date: 'd MMMM y, HH:mm' }}
      @if (alert().description; as description) {
        · {{ description }}
      }
    </p>

    <ul class="mt-4 space-y-1 text-sm">
      @for (reason of alert().reasons; track reason) {
        <li class="flex gap-2"><span class="material-symbols-outlined text-base text-danger" aria-hidden="true">error</span>{{ reason }}</li>
      }
    </ul>

    @if (alert().status === 'Open') {
      @if (confirming()) {
        <form class="mt-4 flex flex-wrap items-end gap-3" (ngSubmit)="confirmMine()">
          <label class="field min-w-56 flex-1">
            <span class="field-label">Onaylamak için şifreniz</span>
            <input class="input" type="password" name="password" autocomplete="current-password" [ngModel]="password()" (ngModelChange)="password.set($event)" />
          </label>
          <button type="submit" class="btn-primary" [disabled]="busy() || password().length === 0">Onayla</button>
          <button type="button" class="btn-secondary" [disabled]="busy()" (click)="confirming.set(false)">Vazgeç</button>
        </form>
      } @else {
        <div class="mt-4 flex flex-wrap gap-3">
          <button type="button" class="btn-danger" [disabled]="busy()" (click)="answer.emit({ answer: 'NotMine' })">Bu işlemi ben yapmadım</button>
          <button type="button" class="btn-secondary" [disabled]="busy()" (click)="confirming.set(true)">Bu işlem bana ait</button>
        </div>
      }
    } @else if (alert().answeredAt; as answeredAt) {
      <p class="mt-4 text-xs text-ink-faint">{{ answeredAt | date: 'd MMMM y, HH:mm' }} tarihinde yanıtladınız.</p>
    }
  `,
})
export class SecurityAlertCardComponent {
  readonly alert = input.required<SecurityAlert>();
  readonly busy = input(false);
  readonly answer = output<SecurityAlertAnswer>();

  protected readonly printed = formatIban;
  protected readonly status = computed(() => STATUS[this.alert().status]);
  protected readonly confirming = signal(false);
  protected readonly password = signal('');

  protected confirmMine(): void {
    if (this.password().length > 0) this.answer.emit({ answer: 'Mine', password: this.password() });
  }
}
