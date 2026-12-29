namespace Receipts;

public static class EmailCheck
{
    // The caller logs the problem and shows it to the customer.
    public static void Require(string address)
    {
        if (!address.Contains('@')) throw new FormatException("The e-mail address has no @ sign.");
    }
}
