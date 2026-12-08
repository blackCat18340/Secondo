cmake_minimum_required(VERSION 3.22.1)
project(secondo_cpu_affinity LANGUAGES CXX)

add_library(secondo_cpu_affinity SHARED
    cpu_affinity.cpp
)

target_compile_features(secondo_cpu_affinity PRIVATE cxx_std_17)
target_compile_options(secondo_cpu_affinity PRIVATE -O3 -Wall -Wextra -Wno-unused-parameter)
