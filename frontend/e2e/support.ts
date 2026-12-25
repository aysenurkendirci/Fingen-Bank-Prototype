import { APIRequestContext, Page, expect } from '@playwright/test';

/** A valid T.C. identity number that is different on every call, so every test signs up its own customer. */
export function newTcNo(): string {
  const d = [1 + Math.floor(Math.random() * 9), ...Array.from({ length: 8 }, () => Math.floor(Math.random() * 10))];
  const tenth = ((((d[0] + d[2] + d[4] + d[6] + d[8]) * 7 - (d[1] + d[3] + d[5] + d[7])) % 10) + 10) % 10;
  const eleventh = (d.reduce((a, b) => a + b, 0) + tenth) % 10;
  return d.join('') + tenth + eleventh;
}

export interface Customer {
  tcNo: string;
  password: string;
}

export const field = (page: Page, name: string) => page.locator(`[formcontrolname=${name}]`);

/** Signs up through the form and lands on the sign-in page with the identity number filled in. */
export async function signUp(page: Page, password = 'Deneme1234!x'): Promise<Customer> {
  const tcNo = newTcNo();
  await page.goto('/auth/register');
  await field(page, 'firstName').fill('Deniz');
  await field(page, 'lastName').fill('Kaya');
  await field(page, 'tcNo').fill(tcNo);
  await field(page, 'email').fill(`deniz.${tcNo}@example.com`);
  await field(page, 'phone').fill('5551234567');
  await field(page, 'password').fill(password);
  await page.locator('button[type=submit]').click();
  await page.waitForURL('**/auth/login**');
  return { tcNo, password };
}

export async function signIn(page: Page, customer: Customer): Promise<void> {
  await page.goto('/auth/login');
  await field(page, 'tcNo').fill(customer.tcNo);
  await field(page, 'password').fill(customer.password);
  await page.locator('button[type=submit]').click();
  await page.waitForURL('**/dashboard**');
}

export async function newCustomer(page: Page): Promise<Customer> {
  const customer = await signUp(page);
  await signIn(page, customer);
  return customer;
}

export const toast = (page: Page) => page.locator('app-toast-host p').last();

/** Confirms the app's own dialog (not the browser's). */
export async function confirmDialog(page: Page, button: string): Promise<void> {
  const dialog = page.locator('dialog[open]');
  await expect(dialog).toBeVisible();
  await dialog.getByRole('button', { name: button }).click();
}

/** The name signUp registers, as the bank holds it. */
export const holderName = 'Deniz Kaya';

/** Opens a lira demand account through the accounts screen and returns its IBAN without spaces. */
export async function openLiraAccount(page: Page): Promise<string> {
  await page.goto('/dashboard/accounts');
  const before = await page.locator('app-iban-copy').count();
  await page.getByRole('button', { name: 'Hesap aç' }).click();
  await page.getByRole('button', { name: 'Hesabı aç' }).click();
  await expect(page.locator('app-iban-copy')).toHaveCount(before + 1);
  return (await page.locator('app-iban-copy').last().innerText()).replace(/\s/g, '');
}

/**
 * The outside networks are played by the test, with the keys CI gives both the API and the tests. Without them
 * the endpoints do not exist and the tests that need them are skipped.
 */
export const networkKeys = {
  payment: process.env['E2E_PAYMENT_NETWORK_KEY'] ?? '',
  card: process.env['E2E_CARD_NETWORK_KEY'] ?? '',
};

const reference = (prefix: string) => `${prefix}-${crypto.randomUUID()}`.slice(0, 36);

/** Money another bank sent, delivered by the clearing system (docs/adr/0021). */
export async function receiveFromAnotherBank(
  request: APIRequestContext,
  iban: string,
  amount: number,
  description: string,
): Promise<void> {
  const response = await request.post('/api/payment-network/incoming', {
    headers: { 'X-Payment-Network-Key': networkKeys.payment },
    data: {
      reference: reference('fast'),
      targetIban: iban,
      recipientName: holderName,
      senderName: 'ACME Yazılım A.Ş.',
      senderIban: 'TR330006100519786457841326',
      amount,
      currencyCode: 'TRY',
      description,
    },
  });
  expect(response.ok()).toBe(true);
  expect((await response.json()).credited).toBe(true);
}

/** A payment on one of the bank's cards, asked about by the card processor (docs/adr/0018). */
export async function payByCard(
  request: APIRequestContext,
  cardId: number,
  amount: number,
  channel: 'InStore' | 'Contactless' | 'Online',
  merchantName: string,
): Promise<boolean> {
  const response = await request.post('/api/card-network/authorisations', {
    headers: { 'X-Card-Network-Key': networkKeys.card },
    data: { cardId, reference: reference('card'), amount, currencyCode: 'TRY', channel, merchantName },
  });
  expect(response.ok()).toBe(true);
  return (await response.json()).approved;
}
