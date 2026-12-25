export type SecurityAlertStatus = 'Open' | 'Mine' | 'NotMine';

/** A payment the fraud screening found unusual. The payment fields are empty once it has moved to the archive. */
export interface SecurityAlert {
  id: number;
  flaggedAt: string;
  /** Why it was flagged, one sentence per rule. */
  reasons: string[];
  amount: number | null;
  currencyCode: string | null;
  /** The account holder for a transfer, the merchant for a card payment. */
  counterparty: string | null;
  counterpartyIban: string | null;
  description: string | null;
  paidAt: string | null;
  cardPayment: boolean;
  status: SecurityAlertStatus;
  answeredAt: string | null;
}

export type SecurityAlertAnswer = { answer: 'Mine'; password: string } | { answer: 'NotMine' };
