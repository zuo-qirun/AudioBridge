cmake_minimum_required(VERSION 3.22)
project(bridge LANGUAGES C CXX)
include(FetchContent)
set(OPUS_BUILD_PROGRAMS OFF CACHE BOOL "")
set(OPUS_BUILD_TESTING OFF CACHE BOOL "")
FetchContent_Declare(opus
    URL "https://codeload.github.com/xiph/opus/tar.gz/refs/tags/v1.5.2"
    URL_HASH SHA256=9480e329e989f70d69886ded470c7f8cfe6c0667cc4196d4837ac9e668fb7404)
FetchContent_MakeAvailable(opus)
target_compile_options(opus PRIVATE -O2)
add_library(bridge SHARED bridge.cpp output.cpp)
target_compile_features(bridge PRIVATE cxx_std_17)
set_source_files_properties(output.cpp PROPERTIES COMPILE_OPTIONS "-O2")
target_link_libraries(bridge PRIVATE opus aaudio)
