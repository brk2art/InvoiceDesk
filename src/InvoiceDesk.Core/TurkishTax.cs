namespace InvoiceDesk.Core;

public static class TurkishTax
{
    // KDV rates since July 2023 (0 for exemptions). Rates change by law: check before relying on them.
    public static readonly IReadOnlySet<decimal> KdvRates = new HashSet<decimal> { 0m, 0.01m, 0.10m, 0.20m };

    // A VKN is 10 digits. The last one is a check digit computed from the first nine.
    public static bool IsValidVkn(string vkn)
    {
        if (vkn.Length != 10 || !vkn.All(char.IsAsciiDigit)) return false;

        int sum = 0;
        for (int i = 0; i < 9; i++)
        {
            int digit = vkn[i] - '0';
            int tmp = (digit + 10 - (i + 1)) % 10;
            sum += tmp == 9 ? 9 : tmp * (1 << (9 - i)) % 9;   // 1 << n is 2 to the power n
        }

        int check = (10 - sum % 10) % 10;
        return vkn[9] - '0' == check;
    }
}