import { Component, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';

import { SessionService } from '../../core/auth/session.service';
import { BasePage } from '../../core/page/base-page';
import { ConfirmService } from '../../core/ui/confirm.service';
import { ToastService } from '../../core/ui/toast.service';
import { SecurityAlertsApi } from '../../data-access/api/security-alerts.api';
import { SecurityAlert, SecurityAlertAnswer } from '../../data-access/models/security-alert.models';
import { EmptyStateComponent } from '../../shared/ui/empty-state.component';
import { NoticeComponent } from '../../shared/ui/notice.component';
import { PageHeaderComponent } from '../../shared/ui/page-header.component';
import { SkeletonComponent } from '../../shared/ui/skeleton.component';
import { SecurityAlertCardComponent } from './components/security-alert-card.component';

/**
 * Payments the fraud screening found unusual (docs/adr/0020). The money has already moved; the customer says
 * whether it was them. "Not me" stops their cards and ends every session, this one included.
 */
@Component({
  imports: [EmptyStateComponent, NoticeComponent, PageHeaderComponent, SkeletonComponent, SecurityAlertCardComponent],
  template: `
    <app-page-header
      title="Güvenlik uyarıları"
      subtitle="Alışkanlıklarınızdan farklı görünen işlemler. Size ait olup olmadıklarını bildirin."
    />

    @if (error(); as message) {
      <app-notice class="mb-4" [message]="message" />
    }

    @if (loading() && alerts().length === 0) {
      <app-skeleton />
    } @else if (alerts().length === 0) {
      <app-empty-state>Olağan dışı bir işlem görmedik. Böyle bir işlem olursa size bildirim gönderir, burada gösteririz.</app-empty-state>
    } @else {
      @if (open() > 0) {
        <p class="mb-4 text-sm text-ink-soft">{{ open() }} uyarı yanıtınızı bekliyor.</p>
      }
      <div class="grid gap-4 lg:grid-cols-2 items-start">
        @for (alert of alerts(); track alert.id) {
          <app-security-alert-card [alert]="alert" [busy]="busy()" (answer)="onAnswer(alert, $event)" />
        }
      </div>
    }
  `,
})
export class SecurityAlertsPageComponent extends BasePage {
  private readonly api = inject(SecurityAlertsApi);
  private readonly dialog = inject(ConfirmService);
  private readonly toast = inject(ToastService);
  private readonly session = inject(SessionService);
  private readonly router = inject(Router);

  protected readonly alerts = signal<readonly SecurityAlert[]>([]);
  protected readonly open = computed(() => this.alerts().filter((a) => a.status === 'Open').length);

  constructor() {
    super();
    this.load(this.api.list(), (alerts) => this.alerts.set(alerts), 'Güvenlik uyarıları yüklenemedi.');
  }

  protected async onAnswer(alert: SecurityAlert, answer: SecurityAlertAnswer): Promise<void> {
    if (answer.answer === 'Mine') {
      this.act(this.api.answer(alert.id, answer), {
        fallback: 'Yanıtınız kaydedilemedi.',
        onDone: (updated) => {
          this.replace(updated);
          this.toast.show('Teşekkürler, uyarı kapatıldı.');
        },
        onConflict: () => this.reload(),
      });
      return;
    }

    const yes = await this.dialog.ask({
      title: 'Bu işlemi siz yapmadınız mı?',
      message:
        'Bütün kartlarınız geçici olarak kapatılacak ve açık olan bütün oturumlarınız, bu oturum da dahil, sonlandırılacak. ' +
        'Yeniden giriş yapıp şifrenizi değiştirin; ekibimiz sizinle iletişime geçecek.',
      confirmLabel: 'Ben yapmadım',
      danger: true,
    });
    if (!yes) return;

    this.act(this.api.answer(alert.id, answer), {
      fallback: 'Bildiriminiz kaydedilemedi. Lütfen bankamızı arayın.',
      onDone: () => {
        // The server has already ended every session, this one included.
        this.session.end();
        this.router.navigate(['/auth/login'], { queryParams: { reported: '1' } });
      },
      onConflict: () => this.reload(),
    });
  }

  private replace(updated: SecurityAlert): void {
    this.alerts.update((alerts) => alerts.map((a) => (a.id === updated.id ? updated : a)));
  }

  private reload(): void {
    this.api.list().subscribe({ next: (alerts) => this.alerts.set(alerts), error: () => undefined });
  }
}
