#include <jni.h>
#include <dirent.h>
#include <errno.h>
#include <sched.h>
#include <sys/resource.h>
#include <sys/syscall.h>
#include <unistd.h>

#include <cstdint>
#include <cstdlib>
#include <fstream>
#include <sstream>
#include <string>

namespace {

int CpuSetToMask31(const cpu_set_t& set) noexcept {
    int mask = 0;
    for (int cpu = 0; cpu < 31; ++cpu) {
        if (CPU_ISSET(cpu, &set)) {
            mask |= (1 << cpu);
        }
    }
    return mask;
}

void Mask31ToCpuSet(int mask, cpu_set_t& set) noexcept {
    CPU_ZERO(&set);
    for (int cpu = 0; cpu < 31; ++cpu) {
        if ((mask & (1 << cpu)) != 0) {
            CPU_SET(cpu, &set);
        }
    }
}

}

extern "C" {

JNIEXPORT jint JNICALL
Java_com_secondo_client_CpuTopologyScheduler_nativeGetProcessCpusetMask(
    JNIEnv*, jclass
) {
    cpu_set_t set;
    CPU_ZERO(&set);
    if (sched_getaffinity(0, sizeof(set), &set) != 0) {
        return 0;
    }
    return static_cast<jint>(CpuSetToMask31(set));
}

JNIEXPORT jlongArray JNICALL
Java_com_secondo_client_CpuTopologyScheduler_nativeSaveAndApplyThreadScheduling(
    JNIEnv* env, jclass, jint reqTid, jint targetMask, jint targetNice
) {
    pid_t tid = (reqTid > 0)
        ? static_cast<pid_t>(reqTid)
        : static_cast<pid_t>(syscall(SYS_gettid));
    cpu_set_t prevSet;
    CPU_ZERO(&prevSet);
    int prevMask = 0;
    if (sched_getaffinity(tid, sizeof(prevSet), &prevSet) == 0) {
        prevMask = CpuSetToMask31(prevSet);
    }

    errno = 0;
    int prevNice = getpriority(PRIO_PROCESS, static_cast<id_t>(tid));
    if (prevNice == -1 && errno != 0) {
        prevNice = INT32_MIN;
    }

    bool ok = true;
    int actualMask = prevMask;
    if (targetMask > 0) {
        cpu_set_t newSet;
        Mask31ToCpuSet(targetMask, newSet);
        if (sched_setaffinity(tid, sizeof(newSet), &newSet) == 0) {
            cpu_set_t verifySet;
            CPU_ZERO(&verifySet);
            if (sched_getaffinity(tid, sizeof(verifySet), &verifySet) == 0) {
                actualMask = CpuSetToMask31(verifySet);
            } else {
                actualMask = targetMask;
            }
        } else {
            ok = false;
        }
    }
    if (targetNice != INT32_MIN) {
        if (setpriority(PRIO_PROCESS, static_cast<id_t>(tid), targetNice) != 0) {
            if (targetMask <= 0) {
                ok = false;
            }
        }
    }

    jlong outVals[5] = {
        ok ? 1LL : 0LL,
        static_cast<jlong>(tid),
        static_cast<jlong>(prevMask),
        static_cast<jlong>(prevNice),
        static_cast<jlong>(actualMask)
    };
    jlongArray arr = env->NewLongArray(5);
    if (arr) {
        env->SetLongArrayRegion(arr, 0, 5, outVals);
    }
    return arr;
}

JNIEXPORT jboolean JNICALL
Java_com_secondo_client_CpuTopologyScheduler_nativeRestoreThreadScheduling(
    JNIEnv*, jclass, jint tidVal, jint prevMask, jint prevNice
) {
    pid_t tid = (tidVal > 0)
        ? static_cast<pid_t>(tidVal)
        : static_cast<pid_t>(syscall(SYS_gettid));
    bool ok = true;
    if (prevMask > 0) {
        cpu_set_t restoreSet;
        Mask31ToCpuSet(prevMask, restoreSet);
        if (sched_setaffinity(tid, sizeof(restoreSet), &restoreSet) != 0) {
            ok = false;
        }
    }
    if (prevNice != INT32_MIN) {
        setpriority(PRIO_PROCESS, static_cast<id_t>(tid), prevNice);
    }
    return ok ? JNI_TRUE : JNI_FALSE;
}

JNIEXPORT jstring JNICALL
Java_com_secondo_client_CpuTopologyScheduler_nativeFindCodecThreads(
    JNIEnv* env, jclass
) {
    std::ostringstream oss;
    DIR* dir = opendir("/proc/self/task");
    if (!dir) {
        return env->NewStringUTF("");
    }
    struct dirent* ent;
    while ((ent = readdir(dir)) != nullptr) {
        if (ent->d_name[0] < '0' || ent->d_name[0] > '9') continue;
        pid_t tid = static_cast<pid_t>(std::atoi(ent->d_name));
        if (tid <= 0) continue;

        std::string commPath = std::string("/proc/self/task/") + ent->d_name + "/comm";
        std::ifstream cf(commPath);
        std::string comm;
        if (!std::getline(cf, comm)) continue;
        while (!comm.empty() && (comm.back() == '\n' || comm.back() == '\r')) {
            comm.pop_back();
        }
        if (comm.find("MediaCodec") == std::string::npos
            && comm.find("CodecLooper") == std::string::npos) {
            continue;
        }

        cpu_set_t set;
        CPU_ZERO(&set);
        int mask = (sched_getaffinity(tid, sizeof(set), &set) == 0)
            ? CpuSetToMask31(set)
            : 0;
        for (char& ch : comm) {
            if (ch == '|' || ch == '\n') ch = '_';
        }
        oss << tid << '|' << comm << '|' << mask << '\n';
    }
    closedir(dir);
    return env->NewStringUTF(oss.str().c_str());
}

}
