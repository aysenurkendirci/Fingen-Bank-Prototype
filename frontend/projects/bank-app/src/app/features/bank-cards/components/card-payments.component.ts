import { CurrencyPipe, DatePipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, input } from '@angular/core';

import { CardPayment } from '../../../data-access/models/banking.models';

const CHANNELS: Record<CardPayment['channel'], string> = {
  InStore: 'Mağazada',
  Contactless: 'Temassız',
  Online: 'İnternetten',
};

/**
 * The newest payments on one card. A refused one says why, in words the customer can act on: most reasons are a
 * switch or a limit just above, on the same card.
 */
@Component({
  selector: 'app-card-payments',
  imports: [CurrencyPipe, DatePipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block' },
  template: `
    <h3 class="text-sm font-medium text-ink">Son kart ödemeleri</h3>
    @if (payments().length === 0) {
      <p class="mt-2 text-sm text-ink-faint">Bu kartla henüz ödeme yapılmadı.</p>
    } @else {
      <ul class="mt-2 divide-y divide-line" data-testid="card-payments">
        @for (payment of payments(); track payment.id) {
          <li class="flex items-start justify-between gap-4 py-2.5">
            <div class="min-w-0">
              <p class="text-sm text-ink truncate">{{ payment.merchantName }}</p>
              <p class="meta text-xs text-ink-faint mt-0.5">
                <span>{{ payment.createdAt | date: 'd MMM y, HH:mm' }}</span>
                <span>{{ channels[payment.channel] }}</span>
              </p>
              @if (payment.reason; as reason) {
                <p class="text-xs text-danger mt-1">Onaylanmadı: {{ reason }}</p>
              }
            </div>
            <p class="text-sm font-medium tabular-nums shrink-0" [class]="payment.approved ? 'text-ink' : 'text-ink-faint line-through'">
              −{{ payment.amount | currency: payment.currencyCode : 'symbol-narrow' }}
            </p>
          </li>
        }
      </ul>
    }
  `,
})
export class CardPaymentsComponent {
  readonly payments = input.required<readonly CardPayment[]>();

  protected readonly channels = CHANNELS;
}
