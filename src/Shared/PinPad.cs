using System;
using System.Security.Cryptography;

// Digit order of the randomized on-screen PIN keypad, shared by the Gate and the UI (C# 5).
internal static class PinPad
{
    // 0-9, each once, in a new order.
    internal static int[] Shuffled()
    {
        using (var random = RandomNumberGenerator.Create())
        {
            var buffer = new byte[1];
            return Shuffled(delegate(int bound)
            {
                // Values above the last full multiple of bound are drawn again, so no digit is favoured.
                int limit = 256 - 256 % bound;
                do { random.GetBytes(buffer); } while (buffer[0] >= limit);
                return buffer[0] % bound;
            });
        }
    }

    // Fisher-Yates. nextBelow(n) returns a value from 0 to n - 1.
    internal static int[] Shuffled(Func<int, int> nextBelow)
    {
        var digits = new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 };
        for (int i = digits.Length - 1; i > 0; i--)
        {
            int j = nextBelow(i + 1);
            int swap = digits[i];
            digits[i] = digits[j];
            digits[j] = swap;
        }
        return digits;
    }
}
