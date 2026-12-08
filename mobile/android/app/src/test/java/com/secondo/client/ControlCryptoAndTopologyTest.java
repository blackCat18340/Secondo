package com.secondo.client;

import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.security.GeneralSecurityException;
import java.util.Arrays;
import java.util.List;

public final class ControlCryptoAndTopologyTest {
    private static final String GOLDEN_HEX_SEQ0_LEN32 =
        "2e2508f9a6a4b88364c0e485ccd785e2549e333c645da1c4544d8b646a7cfe617faa3a4a967eabf94912076d3c53f9d5";

    private static byte[] goldenKey() {
        byte[] k = new byte[32];
        for (int i = 0; i < 32; i++) k[i] = (byte) ((i * 11 + 5) & 0xFF);
        return k;
    }

    private static byte[] goldenHeader(long seq, int payloadLenWithTag) {
        ByteBuffer b = ByteBuffer.allocate(32).order(ByteOrder.LITTLE_ENDIAN);
        b.putInt(0x31474253);
        b.putShort((short) 1);
        b.putShort((short) 9);
        b.putInt(0);
        b.putInt(payloadLenWithTag);
        b.putLong(seq);
        b.putLong(123456789L);
        return b.array();
    }

    private static byte[] goldenPayload(int len) {
        byte[] p = new byte[len];
        for (int i = 0; i < len; i++) p[i] = (byte) ((i * 31 + 17) & 0xFF);
        return p;
    }

    private static String toHex(byte[] bytes) {
        StringBuilder sb = new StringBuilder(bytes.length * 2);
        for (byte b : bytes) sb.append(String.format("%02x", b & 0xFF));
        return sb.toString();
    }

    private static void check(boolean cond, String msg) {
        if (!cond) throw new AssertionError("FAILED: " + msg);
    }

    private static void expectCryptoFailure(boolean enc, byte[] key, byte[] hdr, byte[] data, String label) {
        try {
            ControlChannelCrypto.crypt(enc, key, hdr, data);
            throw new AssertionError("Expected GeneralSecurityException for: " + label);
        } catch (GeneralSecurityException expected) {
        }
    }

    private static void testControlCrypto() throws Exception {
        byte[] key = goldenKey();
        for (int size : new int[] { 0, 32, 3500, 16384 }) {
            byte[] plain = goldenPayload(size);
            byte[] hdr = goldenHeader(42L + size, size + 16);
            byte[] enc = ControlChannelCrypto.crypt(true, key, hdr, plain);
            check(enc.length == size + 16, "ciphertext length for size=" + size);
            byte[] dec = ControlChannelCrypto.crypt(false, key, hdr, enc);
            check(Arrays.equals(plain, dec), "roundtrip plaintext for size=" + size);
        }

        byte[] g32 = goldenPayload(32);
        byte[] gHdr = goldenHeader(0L, 48);
        byte[] gEnc = ControlChannelCrypto.crypt(true, key, gHdr, g32);
        check(GOLDEN_HEX_SEQ0_LEN32.equals(toHex(gEnc)), "Golden vector mismatch vs Dart");

        byte[] plain = goldenPayload(128);
        byte[] hdr = goldenHeader(7L, plain.length + 16);
        byte[] ct = ControlChannelCrypto.crypt(true, key, hdr, plain);

        byte[] badTag = ct.clone();
        badTag[badTag.length - 1] ^= 0x01;
        expectCryptoFailure(false, key, hdr, badTag, "1-bit tag flip");

        byte[] wrongSeqHdr = goldenHeader(8L, plain.length + 16);
        expectCryptoFailure(false, key, wrongSeqHdr, ct, "wrong nonce/sequence");

        byte[] badAad = hdr.clone();
        badAad[24] ^= (byte) 0x80;
        expectCryptoFailure(false, key, badAad, ct, "1-bit AAD flip");

        for (int trunc : new int[] { 0, 8, 15, ct.length - 1 }) {
            expectCryptoFailure(false, key, hdr, Arrays.copyOf(ct, trunc), "truncated len=" + trunc);
        }
        expectCryptoFailure(true, new byte[16], hdr, plain, "short key");
        System.out.println("  [PASS] ControlChannelCrypto Golden Vectors & Security Rejection");
    }

    private static void testTopologyClassifier() {
        List<CpuTopologyScheduler.CpuCoreInfo> mt8792 = Arrays.asList(
            new CpuTopologyScheduler.CpuCoreInfo(0, true, 2200000, 221, true),
            new CpuTopologyScheduler.CpuCoreInfo(1, true, 2200000, 221, true),
            new CpuTopologyScheduler.CpuCoreInfo(2, true, 2200000, 221, true),
            new CpuTopologyScheduler.CpuCoreInfo(3, true, 2200000, 221, true),
            new CpuTopologyScheduler.CpuCoreInfo(4, true, 3200000, 996, true),
            new CpuTopologyScheduler.CpuCoreInfo(5, true, 3200000, 996, true),
            new CpuTopologyScheduler.CpuCoreInfo(6, true, 3200000, 996, true),
            new CpuTopologyScheduler.CpuCoreInfo(7, true, 3350000, 1024, true)
        );
        CpuTopologyScheduler.Topology tMtk = CpuTopologyScheduler.classifyTopology(mt8792, 0xFF);
        check(tMtk.tierCount == 3, "MT8792 tierCount=3");
        check(tMtk.littleMask == 0x0F, "MT8792 little=0x0F");
        check(tMtk.nonPrimeBigMask == 0x70, "MT8792 nonPrimeBig=0x70");
        check(tMtk.primeMask == 0x80, "MT8792 prime=0x80");
        check(CpuTopologyScheduler.resolveDecoderMask(tMtk) == 0x70, "MT8792 decoder=0x70");

        List<CpuTopologyScheduler.CpuCoreInfo> sd8g3 = Arrays.asList(
            new CpuTopologyScheduler.CpuCoreInfo(0, true, 2265600, 380, true),
            new CpuTopologyScheduler.CpuCoreInfo(1, true, 2265600, 380, true),
            new CpuTopologyScheduler.CpuCoreInfo(2, true, 2956800, 740, true),
            new CpuTopologyScheduler.CpuCoreInfo(3, true, 2956800, 740, true),
            new CpuTopologyScheduler.CpuCoreInfo(4, true, 3148800, 920, true),
            new CpuTopologyScheduler.CpuCoreInfo(5, true, 3148800, 920, true),
            new CpuTopologyScheduler.CpuCoreInfo(6, true, 3148800, 920, true),
            new CpuTopologyScheduler.CpuCoreInfo(7, true, 3302400, 1024, true)
        );
        CpuTopologyScheduler.Topology tSd = CpuTopologyScheduler.classifyTopology(sd8g3, 0xFF);
        check(tSd.tierCount == 4, "SD8G3 tierCount=4");
        check(tSd.nonPrimeBigMask == 0x70, "SD8G3 picks upper 3 non-prime big cores");
        check(tSd.primeMask == 0x80, "SD8G3 prime=cpu7");
        check(CpuTopologyScheduler.resolveDecoderMask(tSd) == 0x70, "SD8G3 decoder=0x70");

        List<CpuTopologyScheduler.CpuCoreInfo> dual = Arrays.asList(
            new CpuTopologyScheduler.CpuCoreInfo(0, true, 1800000, 400, true),
            new CpuTopologyScheduler.CpuCoreInfo(1, true, 1800000, 400, true),
            new CpuTopologyScheduler.CpuCoreInfo(2, true, 1800000, 400, true),
            new CpuTopologyScheduler.CpuCoreInfo(3, true, 1800000, 400, true),
            new CpuTopologyScheduler.CpuCoreInfo(4, true, 2600000, 1024, true),
            new CpuTopologyScheduler.CpuCoreInfo(5, true, 2600000, 1024, true),
            new CpuTopologyScheduler.CpuCoreInfo(6, true, 2600000, 1024, true),
            new CpuTopologyScheduler.CpuCoreInfo(7, true, 2600000, 1024, true)
        );
        CpuTopologyScheduler.Topology tDual = CpuTopologyScheduler.classifyTopology(dual, 0xFF);
        check(tDual.tierCount == 2 && tDual.nonPrimeBigMask == 0xF0 && tDual.primeMask == 0, "Dual 4+4");
        check(CpuTopologyScheduler.resolveDecoderMask(tDual) == 0xF0, "Dual 4+4 decoder=0xF0");

        CpuTopologyScheduler.Topology tRestricted = CpuTopologyScheduler.classifyTopology(mt8792, 0x0F);
        check(tRestricted.onlineAllowedMask == 0x0F, "Restricted cpuset=0x0F");
        check(CpuTopologyScheduler.resolveDecoderMask(tRestricted) == 0, "Restricted safe fallback=0");

        List<CpuTopologyScheduler.CpuCoreInfo> homo = Arrays.asList(
            new CpuTopologyScheduler.CpuCoreInfo(0, true, 2000000, 1024, true),
            new CpuTopologyScheduler.CpuCoreInfo(1, true, 2000000, 1024, true),
            new CpuTopologyScheduler.CpuCoreInfo(2, true, 2000000, 1024, true),
            new CpuTopologyScheduler.CpuCoreInfo(3, true, 2000000, 1024, true)
        );
        CpuTopologyScheduler.Topology tHomo = CpuTopologyScheduler.classifyTopology(homo, 0x0F);
        check(CpuTopologyScheduler.resolveDecoderMask(tHomo) == 0, "Homogeneous fallback=0");

        System.out.println("  [PASS] CpuTopologyScheduler Cross-SoC & Cpuset Classification Tests");
    }

    public static void main(String[] args) throws Exception {
        System.out.println("Running ControlCrypto & CpuTopology unit tests...");
        testControlCrypto();
        testTopologyClassifier();
        System.out.println("ALL CONTROL CRYPTO & TOPOLOGY UNIT TESTS PASSED.");
    }
}
