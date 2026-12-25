import { Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { forkJoin } from 'rxjs';

import { BasePage } from '../../core/page/base-page';
import { ConfirmService } from '../../core/ui/confirm.service';
import { ToastService } from '../../core/ui/toast.service';
import { formatIban } from '../../core/util/iban';
import { AccountsApi, BankCardsApi } from '../../data-access/api/banking.api';
import { Account, CardPayment, CardSettingsRequest, CardSettingsResponse } from '../../data-access/models/banking.models';
import { CardItem } from '../../data-access/models/dashboard.models';
import { BankCardTileComponent } from '../../shared/finance/bank-card-tile.component';
import { EmptyStateComponent } from '../../shared/ui/empty-state.component';
import { NoticeComponent } from '../../shared/ui/notice.component';
import { PageHeaderComponent } from '../../shared/ui/page-header.component';
import { SkeletonComponent } from '../../shared/ui/skeleton.component';
import { CardPaymentsComponent } from './components/card-payments.component';
import { CardSettingsComponent } from './components/card-settings.component';

/** The cards the bank issued: usage switches, spending limits, a temporary block and the newest payments. */
@Component({
  imports: [FormsModule, RouterLink, BankCardTileComponent, CardPaymentsComponent, CardSettingsComponent, EmptyStateComponent, NoticeComponent, PageHeaderComponent, SkeletonComponent],
  template: `
    <app-page-header title="Banka kartlarım" subtitle="Temassız ödemeyi, internetten alışverişi ve limitleri siz belirlersiniz. Kartınızı kaybettiyseniz buradan hemen kapatın.">
      @if (cardless().length > 0) {
        <button type="button" class="btn-secondary" (click)="issuing.set(!issuing())">Banka kartı al</button>
      }
    </app-page-header>

    @if (error(); as message) {
      <app-notice class="mb-4" [message]="message" />
    }

    @if (issuing() && cardless().length > 0) {
      <form class="panel mb-6 flex flex-wrap items-end gap-3" (ngSubmit)="issue()">
        <label class="field">
          <span class="field-label">Kartın bağlanacağı hesap</span>
          <select class="input" name="account" [(ngModel)]="accountId">
            @for (account of cardless(); track account.id) {
              <option [ngValue]="account.id">Vadesiz TL, {{ iban(account.iban) }}</option>
            }
          </select>
        </label>
        <button type="submit" class="btn-primary" [disabled]="busy()">{{ busy() ? 'Hazırlanıyor...' : 'Kartı oluştur' }}</button>
        <button type="button" class="btn-secondary" (click)="issuing.set(false)">Vazgeç</button>
        <p class="basis-full text-sm text-ink-soft">
          Kart temassız ödemeye ve internetten alışverişe açık, günlük 20.000 TL ve aylık 100.000 TL limitle başlar. İsterseniz hemen değiştirebilirsiniz.
        </p>
      </form>
    }

    @if (loading() && cards().length === 0) {
      <app-skeleton />
    } @else if (cards().length === 0 && !error()) {
      <app-empty-state>
        Size tanımlı bir banka kartı yok.
        @if (cardless().length > 0) {
          "Banka kartı al"a basın, kartınız hemen hazır olsun.
        } @else if (accountsLoaded()) {
          Kart vadesiz TL hesaba bağlanır; önce <a class="btn-link" routerLink="/dashboard/accounts">bir hesap açın</a>.
        }
      </app-empty-state>
    } @else {
      <div class="space-y-4">
        @for (card of cards(); track card.cardId) {
          <section class="panel">
            <div class="flex flex-col md:flex-row gap-6">
              <app-bank-card-tile [card]="card" />
              <app-card-settings class="flex-1 min-w-0" [card]="card" [busy]="busy()" (save)="save(card, $event)" (toggleBlock)="toggleBlock(card)" />
            </div>
            <app-card-payments class="mt-6 pt-4 border-t border-line" [payments]="paymentsOf(card.cardId)" />
          </section>
        }
      </div>
    }
  `,
})
export class BankCardsPageComponent extends BasePage {
  private readonly api = inject(BankCardsApi);
  private readonly accountsApi = inject(AccountsApi);
  private readonly dialog = inject(ConfirmService);
  private readonly toast = inject(ToastService);

  protected readonly cards = signal<readonly CardItem[]>([]);
  protected readonly payments = signal<Readonly<Record<number, readonly CardPayment[]>>>({});
  private readonly accounts = signal<readonly Account[]>([]);
  protected readonly accountsLoaded = signal(false);
  protected readonly issuing = signal(false);
  protected accountId: number | null = null;
  protected readonly iban = formatIban;

  /** Lira demand accounts without a card that is still in use; the API issues a debit card only on one of these. */
  protected readonly cardless = computed(() => {
    const carded = new Set(this.cards().filter((card) => card.status !== 'Cancelled').map((card) => card.accountId));
    return this.accounts().filter(
      (account) => account.accountType === 'Demand' && account.currencyCode === 'TRY' && account.status === 'Active' && !carded.has(account.id),
    );
  });

  constructor() {
    super();
    this.loadCards();
  }

  /** The accounts come along so the page knows which of them could still get a card. */
  private loadCards(): void {
    this.load(forkJoin({ cards: this.api.list(), accounts: this.accountsApi.list() }), ({ cards, accounts }) => {
      this.cards.set(cards);
      this.accounts.set(accounts);
      this.accountsLoaded.set(true);
      this.loadPayments(cards);
    }, 'Kartlar yüklenemedi.');
  }

  protected issue(): void {
    const accountId = this.accountId ?? this.cardless()[0]?.id;
    if (accountId === undefined) return;
    this.act(this.api.issue(accountId), {
      fallback: 'Kart oluşturulamadı.',
      onDone: () => {
        this.issuing.set(false);
        this.accountId = null;
        this.toast.show('Banka kartınız hazır.');
        this.loadCards();
      },
    });
  }

  /** Empty until the payments arrive, and for a card the list did not cover. */
  protected paymentsOf(cardId: number): readonly CardPayment[] {
    const payments: readonly CardPayment[] | undefined = this.payments()[cardId];
    return payments ?? [];
  }

  private loadPayments(cards: readonly CardItem[]): void {
    if (cards.length === 0) return;
    this.load(
      forkJoin(cards.map((card) => this.api.payments(card.cardId))),
      (lists) => this.payments.set(Object.fromEntries(cards.map((card, i) => [card.cardId, lists[i]]))),
      'Kart ödemeleri yüklenemedi.',
    );
  }

  protected save(card: CardItem, settings: CardSettingsRequest): void {
    this.act(this.api.updateSettings(card.cardId, settings), {
      fallback: 'Kart ayarları kaydedilemedi.',
      onDone: (updated) => {
        this.apply(updated);
        this.toast.show('Kart ayarlarınız kaydedildi.');
      },
    });
  }

  protected async toggleBlock(card: CardItem): Promise<void> {
    const block = card.status !== 'Blocked';
    if (block) {
      const yes = await this.dialog.ask({
        title: 'Kart geçici olarak kapatılsın mı?',
        message: `${card.cardNoMasked} numaralı kartla, yeniden açana kadar işlem yapılamaz.`,
        confirmLabel: 'Kapat',
        danger: true,
      });
      if (!yes) return;
    }

    this.act(this.api.setBlocked(card.cardId, block), {
      fallback: 'Kartın durumu değiştirilemedi.',
      onDone: (updated) => {
        this.apply(updated);
        this.toast.show(block ? 'Kartınız geçici olarak kapatıldı.' : 'Kartınız yeniden açıldı.');
      },
    });
  }

  /** The response carries the card's new state, so there is no need to fetch the list again. */
  private apply(updated: CardSettingsResponse): void {
    this.cards.update((cards) =>
      cards.map((card) =>
        card.cardId !== updated.id
          ? card
          : {
              ...card,
              status: updated.status,
              settings: { contactless: updated.contactless, onlineUse: updated.onlineUse },
              limits: { dailyLimit: updated.dailyLimit, monthlyLimit: updated.monthlyLimit },
            },
      ),
    );
  }
}
