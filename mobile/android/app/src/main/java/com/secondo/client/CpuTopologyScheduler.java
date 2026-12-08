package com.secondo.client;

import java.io.BufferedReader;
import java.io.File;
import java.io.FileReader;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Comparator;
import java.util.List;

public final class CpuTopologyScheduler {

    public static final int NICE_UNSET = Integer.MIN_VALUE;

    private static final boolean NATIVE_LOADED;

    static {
        boolean loaded;
        try {
            System.loadLibrary("secondo_cpu_affinity");
            loaded = true;
        } catch (Throwable ignored) {
            loaded = false;
        }
        NATIVE_LOADED = loaded;
    }

    public static final class CpuCoreInfo {
        public final int cpuId;
        public final boolean online;
        public final long maxFreqKHz;
        public final int capacity;
        public final boolean allowedByCpuset;

        public CpuCoreInfo(
            int cpuId,
            boolean online,
            long maxFreqKHz,
            int capacity,
            boolean allowedByCpuset
        ) {
            this.cpuId = cpuId;
            this.online = online;
            this.maxFreqKHz = maxFreqKHz;
            this.capacity = capacity;
            this.allowedByCpuset = allowedByCpuset;
        }
    }

    public static final class Topology {
        public final List<CpuCoreInfo> cores;
        public final int totalDetectedCores;
        public final int cpusetAllowedMask;
        public final int onlineAllowedMask;
        public final int littleMask;
        public final int nonPrimeBigMask;
        public final int primeMask;
        public final int bigAllMask;
        public final int tierCount;
        public final String classification;

        public Topology(
            List<CpuCoreInfo> cores,
            int cpusetAllowedMask,
            int onlineAllowedMask,
            int littleMask,
            int nonPrimeBigMask,
            int primeMask,
            int bigAllMask,
            int tierCount,
            String classification
        ) {
            this.cores = Collections.unmodifiableList(new ArrayList<>(cores));
            this.totalDetectedCores = cores.size();
            this.cpusetAllowedMask = cpusetAllowedMask;
            this.onlineAllowedMask = onlineAllowedMask;
            this.littleMask = littleMask;
            this.nonPrimeBigMask = nonPrimeBigMask;
            this.primeMask = primeMask;
            this.bigAllMask = bigAllMask;
            this.tierCount = tierCount;
            this.classification = classification;
        }
    }

    public static final class AffinityLease {
        public final int tid;
        public final String role;
        public final int requestedMask;
        public final int previousMask;
        public final int previousNice;
        public final int appliedMask;
        public final boolean applied;
        public volatile boolean restored;

        public AffinityLease(
            int tid,
            String role,
            int requestedMask,
            int previousMask,
            int previousNice,
            int appliedMask,
            boolean applied
        ) {
            this.tid = tid;
            this.role = role;
            this.requestedMask = requestedMask;
            this.previousMask = previousMask;
            this.previousNice = previousNice;
            this.appliedMask = appliedMask;
            this.applied = applied;
        }
    }

    public static final class SessionAffinityScope {
        private final List<AffinityLease> leases = new ArrayList<>();
        private final Object gate = new Object();
        private boolean closed;

        public AffinityLease applyCurrentThread(String role, int targetMask, int targetNice) {
            synchronized (gate) {
                if (closed) {
                    return new AffinityLease(0, role, targetMask, 0, NICE_UNSET, 0, false);
                }
            }
            AffinityLease lease = CpuTopologyScheduler.saveAndApplyThread(
                0, role, targetMask, targetNice);
            if (lease.applied) {
                synchronized (gate) {
                    if (closed) {
                        CpuTopologyScheduler.restoreLease(lease);
                    } else {
                        leases.add(lease);
                    }
                }
            }
            return lease;
        }

        public AffinityLease applySiblingTid(int tid, String role, int targetMask, int targetNice) {
            if (tid <= 0) {
                return new AffinityLease(tid, role, targetMask, 0, NICE_UNSET, 0, false);
            }
            synchronized (gate) {
                if (closed) {
                    return new AffinityLease(tid, role, targetMask, 0, NICE_UNSET, 0, false);
                }
                for (AffinityLease existing : leases) {
                    if (existing.tid == tid && !existing.restored) {
                        return existing;
                    }
                }
            }
            AffinityLease lease = CpuTopologyScheduler.saveAndApplyThread(
                tid, role, targetMask, targetNice);
            if (lease.applied) {
                synchronized (gate) {
                    if (closed) {
                        CpuTopologyScheduler.restoreLease(lease);
                    } else {
                        leases.add(lease);
                    }
                }
            }
            return lease;
        }

        public void restoreAll() {
            List<AffinityLease> toRestore;
            synchronized (gate) {
                closed = true;
                toRestore = new ArrayList<>(leases);
                leases.clear();
            }
            for (int i = toRestore.size() - 1; i >= 0; i--) {
                CpuTopologyScheduler.restoreLease(toRestore.get(i));
            }
        }
    }

    private static volatile Topology cachedTopology;

    private CpuTopologyScheduler() {}

    public static Topology discoverTopology() {
        Topology t = cachedTopology;
        if (t != null) {
            return t;
        }
        t = probeFromSystem();
        cachedTopology = t;
        return t;
    }

    private static Topology probeFromSystem() {
        int cpusetMask = queryCpusetAllowedMask();
        int cpuCount = Runtime.getRuntime().availableProcessors();
        File cpuDir = new File("/sys/devices/system/cpu");
        int maxCpuId = Math.max(0, cpuCount - 1);
        File[] children = cpuDir.listFiles();
        if (children != null) {
            for (File f : children) {
                String n = f.getName();
                if (n.startsWith("cpu") && n.length() > 3) {
                    try {
                        int id = Integer.parseInt(n.substring(3));
                        if (id >= 0 && id < 31 && id > maxCpuId) {
                            maxCpuId = id;
                        }
                    } catch (NumberFormatException ignored) {
                    }
                }
            }
        }

        List<CpuCoreInfo> cores = new ArrayList<>();
        for (int cpu = 0; cpu <= maxCpuId && cpu < 31; cpu++) {
            File base = new File("/sys/devices/system/cpu/cpu" + cpu);
            if (!base.isDirectory() && cpu >= cpuCount) {
                continue;
            }
            boolean online = readOnline(base, cpu);
            long maxFreq = readLongFile(new File(base, "cpufreq/cpuinfo_max_freq"), 0L);
            if (maxFreq <= 0L) {
                maxFreq = readLongFile(new File(base, "cpufreq/scaling_max_freq"), 0L);
            }
            int capacity = (int) readLongFile(new File(base, "cpu_capacity"), 0L);
            boolean allowed = cpusetMask == 0 || ((cpusetMask & (1 << cpu)) != 0);
            cores.add(new CpuCoreInfo(cpu, online, maxFreq, capacity, allowed));
        }

        if (cpusetMask == 0) {
            for (CpuCoreInfo c : cores) {
                if (c.online) {
                    cpusetMask |= (1 << c.cpuId);
                }
            }
        }
        return classifyTopology(cores, cpusetMask);
    }

    public static Topology classifyTopology(List<CpuCoreInfo> cores, int cpusetAllowedMask) {
        List<CpuCoreInfo> eligible = new ArrayList<>();
        int onlineAllowedMask = 0;
        for (CpuCoreInfo c : cores) {
            if (c.cpuId < 0 || c.cpuId >= 31) continue;
            boolean allowed = c.allowedByCpuset && ((cpusetAllowedMask & (1 << c.cpuId)) != 0);
            if (c.online && allowed) {
                eligible.add(c);
                onlineAllowedMask |= (1 << c.cpuId);
            }
        }

        if (eligible.isEmpty()) {
            return new Topology(cores, cpusetAllowedMask, 0, 0, 0, 0, 0, 0, "empty-fallback");
        }

        boolean useCapacity = hasDistinctPositiveCapacity(eligible);
        boolean useFreq = !useCapacity && hasDistinctPositiveFreq(eligible);

        if (!useCapacity && !useFreq) {
            return new Topology(
                cores,
                cpusetAllowedMask,
                onlineAllowedMask,
                onlineAllowedMask,
                0,
                0,
                0,
                1,
                "homogeneous-fallback"
            );
        }

        eligible.sort(Comparator.comparingLong(c -> perfScore(c, useCapacity)));
        List<List<CpuCoreInfo>> tiers = new ArrayList<>();
        for (CpuCoreInfo c : eligible) {
            long score = perfScore(c, useCapacity);
            if (tiers.isEmpty()) {
                List<CpuCoreInfo> first = new ArrayList<>();
                first.add(c);
                tiers.add(first);
            } else {
                List<CpuCoreInfo> prev = tiers.get(tiers.size() - 1);
                long prevScore = perfScore(prev.get(0), useCapacity);
                if (Math.abs(score - prevScore) * 100L <= Math.max(1L, prevScore) * 2L) {
                    prev.add(c);
                } else {
                    List<CpuCoreInfo> next = new ArrayList<>();
                    next.add(c);
                    tiers.add(next);
                }
            }
        }

        int k = tiers.size();
        int littleMask = 0;
        int nonPrimeBigMask = 0;
        int primeMask = 0;
        String classification;

        if (k == 1) {
            littleMask = maskOf(tiers.get(0));
            classification = "homogeneous-1tier";
        } else if (k == 2) {
            littleMask = maskOf(tiers.get(0));
            nonPrimeBigMask = maskOf(tiers.get(1));
            classification = "dual-cluster-" + tiers.get(0).size() + "+" + tiers.get(1).size();
        } else {
            littleMask = maskOf(tiers.get(0));
            primeMask = maskOf(tiers.get(k - 1));
            List<CpuCoreInfo> upperNonPrime = tiers.get(k - 2);
            if (upperNonPrime.size() >= 2) {
                nonPrimeBigMask = maskOf(upperNonPrime);
            } else {
                for (int t = 1; t < k - 1; t++) {
                    nonPrimeBigMask |= maskOf(tiers.get(t));
                }
            }
            StringBuilder sb = new StringBuilder("multi-cluster-");
            for (int t = 0; t < k; t++) {
                if (t > 0) sb.append('+');
                sb.append(tiers.get(t).size());
            }
            classification = sb.toString();
        }

        return new Topology(
            cores,
            cpusetAllowedMask,
            onlineAllowedMask,
            littleMask,
            nonPrimeBigMask,
            primeMask,
            nonPrimeBigMask | primeMask,
            k,
            classification
        );
    }

    public static int resolveDecoderMask(Topology topo) {
        if (topo == null) {
            return 0;
        }
        return Integer.bitCount(topo.nonPrimeBigMask) >= 2 ? topo.nonPrimeBigMask : 0;
    }

    public static AffinityLease saveAndApplyThread(
        int tid,
        String role,
        int targetMask,
        int targetNice
    ) {
        if (!NATIVE_LOADED || (targetMask <= 0 && targetNice == NICE_UNSET)) {
            return new AffinityLease(tid, role, targetMask, 0, NICE_UNSET, 0, false);
        }
        Topology topo = discoverTopology();
        int clampedMask = targetMask > 0 ? (targetMask & topo.onlineAllowedMask) : 0;
        if (targetMask > 0 && clampedMask == 0) {
            return new AffinityLease(tid, role, targetMask, 0, NICE_UNSET, 0, false);
        }
        long[] res = nativeSaveAndApplyThreadScheduling(tid, clampedMask, targetNice);
        if (res == null || res.length < 5) {
            return new AffinityLease(tid, role, clampedMask, 0, NICE_UNSET, 0, false);
        }
        boolean ok = res[0] != 0L;
        int actualTid = (int) res[1];
        int prevMask = (int) res[2];
        int prevNice = (int) res[3];
        int actualMask = (int) res[4];
        return new AffinityLease(actualTid, role, clampedMask, prevMask, prevNice, actualMask, ok);
    }

    public static boolean restoreLease(AffinityLease lease) {
        if (!NATIVE_LOADED || lease == null || !lease.applied || lease.restored) {
            return false;
        }
        boolean ok = nativeRestoreThreadScheduling(lease.tid, lease.previousMask, lease.previousNice);
        lease.restored = true;
        return ok;
    }

    public static int enforceCodecThreads(
        SessionAffinityScope scope,
        int targetMask,
        int targetNice
    ) {
        if (!NATIVE_LOADED || scope == null || targetMask <= 0) {
            return 0;
        }
        String raw = nativeFindCodecThreads();
        if (raw == null || raw.isEmpty()) {
            return 0;
        }
        int adjusted = 0;
        for (String line : raw.split("\n")) {
            if (line.isEmpty()) continue;
            String[] parts = line.split("\\|");
            if (parts.length < 3) continue;
            try {
                int tid = Integer.parseInt(parts[0]);
                String comm = parts[1];
                int curMask = Integer.parseInt(parts[2]);
                if (curMask != targetMask) {
                    AffinityLease lease = scope.applySiblingTid(
                        tid, "codec:" + comm, targetMask, targetNice);
                    if (lease.applied) {
                        adjusted++;
                    }
                }
            } catch (NumberFormatException ignored) {
            }
        }
        return adjusted;
    }

    public static int queryCpusetAllowedMask() {
        int nativeMask = NATIVE_LOADED ? nativeGetProcessCpusetMask() : 0;
        int procMask = readProcStatusCpusAllowed();
        if (nativeMask != 0 && procMask != 0) {
            return nativeMask & procMask;
        }
        return nativeMask != 0 ? nativeMask : procMask;
    }

    private static int readProcStatusCpusAllowed() {
        File status = new File("/proc/self/status");
        if (!status.isFile()) return 0;
        try (BufferedReader br = new BufferedReader(new FileReader(status))) {
            String line;
            while ((line = br.readLine()) != null) {
                if (line.startsWith("Cpus_allowed:")) {
                    String hex = line.substring("Cpus_allowed:".length()).trim().replace(",", "");
                    if (hex.length() > 8) {
                        hex = hex.substring(hex.length() - 8);
                    }
                    return (int) Long.parseLong(hex, 16);
                }
            }
        } catch (Exception ignored) {
        }
        return 0;
    }

    private static boolean readOnline(File cpuBase, int cpuId) {
        File onlineFile = new File(cpuBase, "online");
        if (!onlineFile.isFile()) {
            return cpuId == 0 || cpuBase.isDirectory();
        }
        return readLongFile(onlineFile, 1L) != 0L;
    }

    private static long readLongFile(File f, long fallback) {
        if (!f.isFile()) return fallback;
        try (BufferedReader br = new BufferedReader(new FileReader(f))) {
            String s = br.readLine();
            if (s != null) {
                return Long.parseLong(s.trim());
            }
        } catch (Exception ignored) {
        }
        return fallback;
    }

    private static boolean hasDistinctPositiveCapacity(List<CpuCoreInfo> list) {
        int first = -1;
        for (CpuCoreInfo c : list) {
            if (c.capacity <= 0) return false;
            if (first < 0) first = c.capacity;
            else if (Math.abs(c.capacity - first) * 100 > first * 2) return true;
        }
        return false;
    }

    private static boolean hasDistinctPositiveFreq(List<CpuCoreInfo> list) {
        long first = -1L;
        for (CpuCoreInfo c : list) {
            if (c.maxFreqKHz <= 0L) return false;
            if (first < 0L) first = c.maxFreqKHz;
            else if (Math.abs(c.maxFreqKHz - first) * 100L > first * 2L) return true;
        }
        return false;
    }

    private static long perfScore(CpuCoreInfo c, boolean useCapacity) {
        return useCapacity ? c.capacity : c.maxFreqKHz;
    }

    private static int maskOf(List<CpuCoreInfo> list) {
        int m = 0;
        for (CpuCoreInfo c : list) {
            m |= (1 << c.cpuId);
        }
        return m;
    }

    private static native int nativeGetProcessCpusetMask();

    private static native long[] nativeSaveAndApplyThreadScheduling(
        int tid, int targetMask, int targetNice);

    private static native boolean nativeRestoreThreadScheduling(
        int tid, int prevMask, int prevNice);

    private static native String nativeFindCodecThreads();
}
