using System.Collections.Concurrent;

namespace ScreenBridge.Protocol;

public static class ReedSolomon
{
    private const int FieldSize = 256;
    private const int FieldPolynomial = 0x11D;

    private static readonly byte[] MultiplyTable = CreateMultiplyTable();
    private static readonly ConcurrentDictionary<
        (int Data, int Parity),
        byte[,]> Matrices = new();

    public static void EncodeParity(
        IReadOnlyList<byte[]> shards,
        int dataShards,
        int parityShards,
        int byteCount)
    {
        Validate(shards, dataShards, parityShards, byteCount);
        byte[,] matrix = GetMatrix(dataShards, parityShards);
        for (int parity = 0; parity < parityShards; parity++)
        {
            byte[] output = shards[dataShards + parity];
            Array.Clear(output, 0, byteCount);
            for (int data = 0; data < dataShards; data++)
            {
                MultiplyAdd(
                    shards[data],
                    output,
                    matrix[dataShards + parity, data],
                    byteCount);
            }
        }
    }

    public static int DecodeMissing(
        IReadOnlyList<byte[]> shards,
        bool[] present,
        int dataShards,
        int parityShards,
        int byteCount)
    {
        Validate(shards, dataShards, parityShards, byteCount);
        if (present.Length < dataShards + parityShards)
        {
            throw new ArgumentException(
                "The shard presence map is too small.",
                nameof(present));
        }

        int missingData = 0;
        for (int index = 0; index < dataShards; index++)
        {
            if (!present[index])
            {
                missingData++;
            }
        }
        if (missingData == 0)
        {
            return 0;
        }

        byte[,] matrix = GetMatrix(dataShards, parityShards);
        var selectedRows = new int[dataShards];
        int selected = 0;
        for (int index = 0;
             index < dataShards + parityShards
                && selected < dataShards;
             index++)
        {
            if (present[index])
            {
                selectedRows[selected++] = index;
            }
        }
        if (selected != dataShards)
        {
            return 0;
        }

        var subMatrix = new byte[dataShards, dataShards];
        for (int row = 0; row < dataShards; row++)
        {
            for (int column = 0; column < dataShards; column++)
            {
                subMatrix[row, column] =
                    matrix[selectedRows[row], column];
            }
        }
        byte[,] inverse = Invert(subMatrix);
        int recovered = 0;
        for (int missing = 0; missing < dataShards; missing++)
        {
            if (present[missing])
            {
                continue;
            }
            byte[] output = shards[missing];
            Array.Clear(output, 0, byteCount);
            for (int input = 0; input < dataShards; input++)
            {
                MultiplyAdd(
                    shards[selectedRows[input]],
                    output,
                    inverse[missing, input],
                    byteCount);
            }
            present[missing] = true;
            recovered++;
        }
        return recovered;
    }

    private static byte[,] GetMatrix(
        int dataShards,
        int parityShards)
    {
        return Matrices.GetOrAdd(
            (dataShards, parityShards),
            static key => CreateMatrix(key.Data, key.Parity));
    }

    private static byte[,] CreateMatrix(
        int dataShards,
        int parityShards)
    {
        int totalShards = dataShards + parityShards;
        var vandermonde = new byte[totalShards, dataShards];
        for (int row = 0; row < totalShards; row++)
        {
            for (int column = 0; column < dataShards; column++)
            {
                vandermonde[row, column] = Power(
                    (byte)row,
                    column);
            }
        }

        var top = new byte[dataShards, dataShards];
        for (int row = 0; row < dataShards; row++)
        {
            for (int column = 0; column < dataShards; column++)
            {
                top[row, column] = vandermonde[row, column];
            }
        }
        return Multiply(vandermonde, Invert(top));
    }

    private static byte[,] Multiply(byte[,] left, byte[,] right)
    {
        int rows = left.GetLength(0);
        int shared = left.GetLength(1);
        if (right.GetLength(0) != shared)
        {
            throw new ArgumentException(
                "Matrix dimensions do not match.",
                nameof(right));
        }
        int columns = right.GetLength(1);
        var result = new byte[rows, columns];
        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < columns; column++)
            {
                byte value = 0;
                for (int index = 0; index < shared; index++)
                {
                    value ^= Multiply(
                        left[row, index],
                        right[index, column]);
                }
                result[row, column] = value;
            }
        }
        return result;
    }

    private static byte[,] Invert(byte[,] matrix)
    {
        int size = matrix.GetLength(0);
        if (matrix.GetLength(1) != size)
        {
            throw new ArgumentException(
                "Only square matrices can be inverted.",
                nameof(matrix));
        }

        var augmented = new byte[size, size * 2];
        for (int row = 0; row < size; row++)
        {
            for (int column = 0; column < size; column++)
            {
                augmented[row, column] = matrix[row, column];
            }
            augmented[row, size + row] = 1;
        }

        for (int column = 0; column < size; column++)
        {
            int pivot = column;
            while (pivot < size && augmented[pivot, column] == 0)
            {
                pivot++;
            }
            if (pivot == size)
            {
                throw new InvalidOperationException(
                    "Reed-Solomon matrix is singular.");
            }
            if (pivot != column)
            {
                SwapRows(augmented, pivot, column);
            }

            byte pivotValue = augmented[column, column];
            if (pivotValue != 1)
            {
                byte inverse = Inverse(pivotValue);
                for (int index = 0; index < size * 2; index++)
                {
                    augmented[column, index] = Multiply(
                        augmented[column, index],
                        inverse);
                }
            }

            for (int row = 0; row < size; row++)
            {
                if (row == column)
                {
                    continue;
                }
                byte factor = augmented[row, column];
                if (factor == 0)
                {
                    continue;
                }
                for (int index = 0; index < size * 2; index++)
                {
                    augmented[row, index] ^= Multiply(
                        factor,
                        augmented[column, index]);
                }
            }
        }

        var result = new byte[size, size];
        for (int row = 0; row < size; row++)
        {
            for (int column = 0; column < size; column++)
            {
                result[row, column] = augmented[row, size + column];
            }
        }
        return result;
    }

    private static void SwapRows(
        byte[,] matrix,
        int left,
        int right)
    {
        int columns = matrix.GetLength(1);
        for (int column = 0; column < columns; column++)
        {
            (matrix[left, column], matrix[right, column]) =
                (matrix[right, column], matrix[left, column]);
        }
    }

    private static byte Power(byte value, int exponent)
    {
        byte result = 1;
        for (int index = 0; index < exponent; index++)
        {
            result = Multiply(result, value);
        }
        return result;
    }

    private static byte Inverse(byte value)
    {
        if (value == 0)
        {
            throw new DivideByZeroException(
                "Zero has no inverse in GF(256).");
        }
        for (int candidate = 1; candidate < FieldSize; candidate++)
        {
            if (Multiply(value, (byte)candidate) == 1)
            {
                return (byte)candidate;
            }
        }
        throw new InvalidOperationException(
            "GF(256) inverse was not found.");
    }

    private static byte Multiply(byte left, byte right)
    {
        return MultiplyTable[(left << 8) | right];
    }

    private static void MultiplyAdd(
        byte[] input,
        byte[] output,
        byte coefficient,
        int byteCount)
    {
        if (coefficient == 0)
        {
            return;
        }
        if (coefficient == 1)
        {
            for (int index = 0; index < byteCount; index++)
            {
                output[index] ^= input[index];
            }
            return;
        }
        int tableOffset = coefficient << 8;
        for (int index = 0; index < byteCount; index++)
        {
            output[index] ^=
                MultiplyTable[tableOffset | input[index]];
        }
    }

    private static byte[] CreateMultiplyTable()
    {
        var table = new byte[FieldSize * FieldSize];
        for (int left = 0; left < FieldSize; left++)
        {
            for (int right = 0; right < FieldSize; right++)
            {
                table[(left << 8) | right] =
                    MultiplySlow((byte)left, (byte)right);
            }
        }
        return table;
    }

    private static byte MultiplySlow(byte left, byte right)
    {
        int a = left;
        int b = right;
        int result = 0;
        while (b != 0)
        {
            if ((b & 1) != 0)
            {
                result ^= a;
            }
            b >>= 1;
            a <<= 1;
            if ((a & 0x100) != 0)
            {
                a ^= FieldPolynomial;
            }
        }
        return (byte)result;
    }

    private static void Validate(
        IReadOnlyList<byte[]> shards,
        int dataShards,
        int parityShards,
        int byteCount)
    {
        if (dataShards is < 1 or > 255
            || parityShards is < 1
            || dataShards + parityShards > 255)
        {
            throw new ArgumentOutOfRangeException(
                nameof(dataShards),
                "Reed-Solomon requires 1 to 255 total shards.");
        }
        if (shards.Count < dataShards + parityShards)
        {
            throw new ArgumentException(
                "Not enough shard buffers were supplied.",
                nameof(shards));
        }
        if (byteCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(byteCount));
        }
        for (int index = 0;
             index < dataShards + parityShards;
             index++)
        {
            if (shards[index].Length < byteCount)
            {
                throw new ArgumentException(
                    "A shard buffer is too small.",
                    nameof(shards));
            }
        }
    }
}
