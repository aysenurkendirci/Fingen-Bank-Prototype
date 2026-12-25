import { Page, expect, test } from '@playwright/test';

import {
  confirmDialog,
  field,
  holderName,
  networkKeys,
  newCustomer,
  openLiraAccount,
  payByCard,
  receiveFromAnotherBank,
  signUp,
  signIn,
  toast,
} from './support';

/** The cards screen loads the card list itself; the card's id is what the processor names it by. */
async function issueCard(page: Page): Promise<number> {
  await page.goto('/dashboard/bank-cards');
  await page.getByRole('button', { name: 'Banka kartı al' }).click();
  const listed = page.waitForResponse((r) => r.url().endsWith('/api/cards') && r.request().method() === 'GET');
  await page.getByRole('button', { name: 'Kartı oluştur' }).click();
  await expect(toast(page)).toHaveText('Banka kartınız hazır.');
  const cards: { cardId: number }[] = await (await listed).json();
  return cards[0].cardId;
}

async function sendMoney(page: Page, iban: string, name: string, amount: string, description: string): Promise<void> {
  await page.goto('/dashboard/transfer');
  await field(page, 'targetIban').pressSequentially(iban);
  await field(page, 'recipientName').fill(name);
  await field(page, 'amount').fill(amount);
  await field(page, 'description').fill(description);
  await page.getByRole('button', { name: 'Devam et' }).click();
  await page.getByRole('button', { name: 'Onayla' }).click();
  await expect(page.getByText('Transfer tamamlandı')).toBeVisible();
}

test.describe('money in and out', () => {
  test.skip(!networkKeys.payment || !networkKeys.card, 'needs the payment and card network keys the API was started with');

  test('a salary from another bank arrives, and card payments show on the card with the reason for a refusal', async ({ page, request }) => {
    await newCustomer(page);
    const iban = await openLiraAccount(page);

    await receiveFromAnotherBank(request, iban, 5_000, 'Aralık maaşı');
    await page.getByRole('link', { name: 'Hareketler' }).first().click();
    await expect(page.getByText('ACME Yazılım A.Ş.: Aralık maaşı')).toBeVisible();

    const cardId = await issueCard(page);
    expect(await payByCard(request, cardId, 249.9, 'Contactless', 'KAHVECİ MODA')).toBe(true);

    await page.getByRole('switch', { name: 'İnternetten alışveriş' }).uncheck();
    await page.getByRole('button', { name: 'Kaydet' }).click();
    await expect(toast(page)).toHaveText('Kart ayarlarınız kaydedildi.');
    expect(await payByCard(request, cardId, 100, 'Online', 'ÇEVRİMİÇİ MAĞAZA')).toBe(false);

    await page.reload();
    const payments = page.getByTestId('card-payments');
    await expect(payments).toContainText('KAHVECİ MODA');
    await expect(payments).toContainText('Onaylanmadı: Kartınızda internet alışverişi kapalı.');

    await page.goto('/dashboard/accounts');
    await expect(page.locator('app-money').first()).toContainText('4.750,10');
  });

  test('money sent on to another customer arrives on their account', async ({ page, browser, request }) => {
    const friendPage = await browser.newPage();
    await newCustomer(friendPage);
    const friendIban = await openLiraAccount(friendPage);

    await newCustomer(page);
    const iban = await openLiraAccount(page);
    await receiveFromAnotherBank(request, iban, 1_000, 'Kira payı');
    await sendMoney(page, friendIban, holderName, '400', 'Akşam yemeği');

    await friendPage.goto('/dashboard/accounts');
    await friendPage.getByRole('link', { name: 'Hareketler' }).first().click();
    await expect(friendPage.getByText('Akşam yemeği')).toBeVisible();
    await friendPage.close();
  });
});

test.describe('security alerts', () => {
  // The screening reads completed transfers from RabbitMQ; CI starts a broker for this job, a laptop usually has none.
  test.skip(!process.env['E2E_MESSAGING'] || !networkKeys.payment, 'needs the broker and the payment network key');

  test('a large first payment is flagged, and "it was not me" ends the session', async ({ page, browser, request }) => {
    const friendPage = await browser.newPage();
    await newCustomer(friendPage);
    const friendIban = await openLiraAccount(friendPage);
    await friendPage.close();

    const customer = await signUp(page);
    await signIn(page, customer);
    const iban = await openLiraAccount(page);
    await receiveFromAnotherBank(request, iban, 20_000, 'Prim');
    await sendMoney(page, friendIban, holderName, '15000', 'Araba kaporası');

    await page.goto('/dashboard/security-alerts');
    await expect(async () => {
      await page.reload();
      await expect(page.getByRole('button', { name: 'Bu işlemi ben yapmadım' })).toBeVisible({ timeout: 2_000 });
    }).toPass({ timeout: 45_000 });

    await page.getByRole('button', { name: 'Bu işlemi ben yapmadım' }).click();
    await confirmDialog(page, 'Ben yapmadım');
    await page.waitForURL('**/auth/login**');
  });
});
