namespace Receipts;

public static class EmailCheck
{
    public static void Require(string address)
    {
        if (!address.Contains('@')) throw new FormatException("The e-mail address has no @ sign.");
    }
}
