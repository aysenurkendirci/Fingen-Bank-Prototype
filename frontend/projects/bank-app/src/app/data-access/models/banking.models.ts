// Accounts, transfers, issued cards and the customer profile; these mirror the matching Bank.Contracts records.
import { AccountStatus, AccountType } from './dashboard.models';

export type AccountCurrency = 'TRY' | 'USD' | 'EUR';

export interface Account {
  id: number;
  iban: string;
  accountType: AccountType;
  currencyCode: string;
  balance: number;
  status: AccountStatus;
  /** For a savings account: the goal it belongs to. */
  goalName?: string | null;
}

export interface StatementEntry {
  entryId: number;
  transferId: number;
  side: 'Debit' | 'Credit';
  amount: number;
  currencyCode: string;
  balanceAfter: number;
  description: string;
  /** Null for a card payment, whose other side is the bank. */
  counterpartyIban: string | null;
  createdAt: string;
}

export interface TransferRequest {
  sourceAccountId: number;
  targetIban: string;
  recipientName: string;
  amount: number;
  description: string;
}

export interface TransferReceipt {
  id: number;
  sourceAccountId: number;
  sourceIban: string;
  targetIban: string;
  recipientName: string;
  amount: number;
  currencyCode: string;
  description: string;
  sourceBalanceAfter: number;
  createdAt: string;
}

export interface CardSettingsRequest {
  contactless: boolean;
  onlineUse: boolean;
  dailyLimit: number;
  monthlyLimit: number;
}

/** A payment on one of the customer's cards; reason says why a refused one was refused. */
export interface CardPayment {
  id: number;
  amount: number;
  currencyCode: string;
  channel: 'InStore' | 'Contactless' | 'Online';
  merchantName: string;
  approved: boolean;
  outcome: string;
  reason: string | null;
  createdAt: string;
}

export interface CardSettingsResponse extends CardSettingsRequest {
  id: number;
  status: string;
}

export interface Profile {
  firstName: string;
  lastName: string;
  maskedTcNo: string;
  email: string;
  phone: string;
  membership: string;
  registeredAt: string;
  lastLoginAt: string | null;
}

/** Mirrors PreferencesResponse; the values are the ones ThemeService knows. */
export interface DisplayPreferences {
  theme: 'system' | 'light' | 'dark';
  accent: 'spruce' | 'ocean' | 'plum' | 'graphite';
  /** Missing from older answers; treated as standard. */
  mode?: 'standard' | 'young';
}

export interface ContactDetails {
  email: string;
  phone: string;
}

export interface PasswordChange {
  currentPassword: string;
  newPassword: string;
}

export interface TwoFactorStatus {
  enabled: boolean;
  enabledAt: string | null;
}

/** A new authenticator key: the app reads setupUri from a QR code, or the secret is typed in. */
export interface TwoFactorSetup {
  secret: string;
  setupUri: string;
}
