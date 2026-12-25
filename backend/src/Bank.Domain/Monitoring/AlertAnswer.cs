namespace Bank.Domain.Monitoring;

/// <summary>The customer's answer to an alert.</summary>
public enum AlertAnswer
{
    /// <summary>The customer made the payment; the alert is closed.</summary>
    Mine,

    /// <summary>Someone else did: the customer's cards are stopped and every session ends.</summary>
    NotMine,
}
