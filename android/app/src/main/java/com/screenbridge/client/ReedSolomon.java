package com.screenbridge.client;

import java.util.Arrays;
import java.util.concurrent.ConcurrentHashMap;

final class ReedSolomon {
    private static final int FIELD_SIZE = 256;
    private static final int FIELD_POLYNOMIAL = 0x11D;
    private static final byte[] MULTIPLY_TABLE = createMultiplyTable();
    private static final ConcurrentHashMap<String, byte[][]> MATRICES =
        new ConcurrentHashMap<>();

    private ReedSolomon() {
    }

    static int decodeMissing(
        byte[][] shards,
        boolean[] present,
        int dataShards,
        int parityShards,
        int byteCount
    ) {
        validate(
            shards,
            present,
            dataShards,
            parityShards,
            byteCount
        );
        int missingData = 0;
        for (int index = 0; index < dataShards; index++) {
            if (!present[index]) {
                missingData++;
            }
        }
        if (missingData == 0) {
            return 0;
        }

        byte[][] matrix = getMatrix(dataShards, parityShards);
        int[] selectedRows = new int[dataShards];
        int selected = 0;
        for (int index = 0;
             index < dataShards + parityShards
                 && selected < dataShards;
             index++) {
            if (present[index]) {
                selectedRows[selected++] = index;
            }
        }
        if (selected != dataShards) {
            return 0;
        }

        byte[][] subMatrix = new byte[dataShards][dataShards];
        for (int row = 0; row < dataShards; row++) {
            System.arraycopy(
                matrix[selectedRows[row]],
                0,
                subMatrix[row],
                0,
                dataShards
            );
        }
        byte[][] inverse = invert(subMatrix);
        int recovered = 0;
        for (int missing = 0; missing < dataShards; missing++) {
            if (present[missing]) {
                continue;
            }
            byte[] output = shards[missing];
            Arrays.fill(output, 0, byteCount, (byte) 0);
            for (int input = 0; input < dataShards; input++) {
                multiplyAdd(
                    shards[selectedRows[input]],
                    output,
                    inverse[missing][input],
                    byteCount
                );
            }
            present[missing] = true;
            recovered++;
        }
        return recovered;
    }

    private static byte[][] getMatrix(
        int dataShards,
        int parityShards
    ) {
        return MATRICES.computeIfAbsent(
            dataShards + ":" + parityShards,
            ignored -> createMatrix(dataShards, parityShards)
        );
    }

    private static byte[][] createMatrix(
        int dataShards,
        int parityShards
    ) {
        int totalShards = dataShards + parityShards;
        byte[][] vandermonde = new byte[totalShards][dataShards];
        for (int row = 0; row < totalShards; row++) {
            for (int column = 0; column < dataShards; column++) {
                vandermonde[row][column] =
                    power((byte) row, column);
            }
        }

        byte[][] top = new byte[dataShards][dataShards];
        for (int row = 0; row < dataShards; row++) {
            System.arraycopy(
                vandermonde[row],
                0,
                top[row],
                0,
                dataShards
            );
        }
        return multiply(vandermonde, invert(top));
    }

    private static byte[][] multiply(byte[][] left, byte[][] right) {
        int rows = left.length;
        int shared = left[0].length;
        if (right.length != shared) {
            throw new IllegalArgumentException(
                "Matrix dimensions do not match"
            );
        }
        int columns = right[0].length;
        byte[][] result = new byte[rows][columns];
        for (int row = 0; row < rows; row++) {
            for (int column = 0; column < columns; column++) {
                byte value = 0;
                for (int index = 0; index < shared; index++) {
                    value ^= multiply(
                        left[row][index],
                        right[index][column]
                    );
                }
                result[row][column] = value;
            }
        }
        return result;
    }

    private static byte[][] invert(byte[][] matrix) {
        int size = matrix.length;
        byte[][] augmented = new byte[size][size * 2];
        for (int row = 0; row < size; row++) {
            if (matrix[row].length != size) {
                throw new IllegalArgumentException(
                    "Only square matrices can be inverted"
                );
            }
            System.arraycopy(
                matrix[row],
                0,
                augmented[row],
                0,
                size
            );
            augmented[row][size + row] = 1;
        }

        for (int column = 0; column < size; column++) {
            int pivot = column;
            while (pivot < size && augmented[pivot][column] == 0) {
                pivot++;
            }
            if (pivot == size) {
                throw new IllegalStateException(
                    "Reed-Solomon matrix is singular"
                );
            }
            if (pivot != column) {
                byte[] swap = augmented[pivot];
                augmented[pivot] = augmented[column];
                augmented[column] = swap;
            }

            byte pivotValue = augmented[column][column];
            if (pivotValue != 1) {
                byte inverse = inverse(pivotValue);
                for (int index = 0; index < size * 2; index++) {
                    augmented[column][index] = multiply(
                        augmented[column][index],
                        inverse
                    );
                }
            }

            for (int row = 0; row < size; row++) {
                if (row == column) {
                    continue;
                }
                byte factor = augmented[row][column];
                if (factor == 0) {
                    continue;
                }
                for (int index = 0; index < size * 2; index++) {
                    augmented[row][index] ^= multiply(
                        factor,
                        augmented[column][index]
                    );
                }
            }
        }

        byte[][] result = new byte[size][size];
        for (int row = 0; row < size; row++) {
            System.arraycopy(
                augmented[row],
                size,
                result[row],
                0,
                size
            );
        }
        return result;
    }

    private static byte power(byte value, int exponent) {
        byte result = 1;
        for (int index = 0; index < exponent; index++) {
            result = multiply(result, value);
        }
        return result;
    }

    private static byte inverse(byte value) {
        if (value == 0) {
            throw new ArithmeticException(
                "Zero has no inverse in GF(256)"
            );
        }
        for (int candidate = 1; candidate < FIELD_SIZE; candidate++) {
            if (multiply(value, (byte) candidate) == 1) {
                return (byte) candidate;
            }
        }
        throw new IllegalStateException(
            "GF(256) inverse was not found"
        );
    }

    private static byte multiply(byte left, byte right) {
        return MULTIPLY_TABLE[
            ((left & 0xFF) << 8) | (right & 0xFF)
        ];
    }

    private static void multiplyAdd(
        byte[] input,
        byte[] output,
        byte coefficient,
        int byteCount
    ) {
        if (coefficient == 0) {
            return;
        }
        if (coefficient == 1) {
            for (int index = 0; index < byteCount; index++) {
                output[index] ^= input[index];
            }
            return;
        }
        int tableOffset = (coefficient & 0xFF) << 8;
        for (int index = 0; index < byteCount; index++) {
            output[index] ^= MULTIPLY_TABLE[
                tableOffset | (input[index] & 0xFF)
            ];
        }
    }

    private static byte[] createMultiplyTable() {
        byte[] table = new byte[FIELD_SIZE * FIELD_SIZE];
        for (int left = 0; left < FIELD_SIZE; left++) {
            for (int right = 0; right < FIELD_SIZE; right++) {
                table[(left << 8) | right] = multiplySlow(
                    (byte) left,
                    (byte) right
                );
            }
        }
        return table;
    }

    private static byte multiplySlow(byte left, byte right) {
        int a = left & 0xFF;
        int b = right & 0xFF;
        int result = 0;
        while (b != 0) {
            if ((b & 1) != 0) {
                result ^= a;
            }
            b >>>= 1;
            a <<= 1;
            if ((a & 0x100) != 0) {
                a ^= FIELD_POLYNOMIAL;
            }
        }
        return (byte) result;
    }

    private static void validate(
        byte[][] shards,
        boolean[] present,
        int dataShards,
        int parityShards,
        int byteCount
    ) {
        if (dataShards < 1
            || dataShards > 255
            || parityShards < 1
            || dataShards + parityShards > 255) {
            throw new IllegalArgumentException(
                "Reed-Solomon requires 1 to 255 total shards"
            );
        }
        int total = dataShards + parityShards;
        if (shards.length < total || present.length < total) {
            throw new IllegalArgumentException(
                "Not enough shard buffers were supplied"
            );
        }
        if (byteCount < 0) {
            throw new IllegalArgumentException(
                "The shard length cannot be negative"
            );
        }
        for (int index = 0; index < total; index++) {
            if (shards[index] == null
                || shards[index].length < byteCount) {
                throw new IllegalArgumentException(
                    "A shard buffer is too small"
                );
            }
        }
    }
}
