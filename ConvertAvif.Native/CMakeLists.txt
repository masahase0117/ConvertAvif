cmake_minimum_required(VERSION 3.15)
project(ConvertAvifNative LANGUAGES C CXX)

set(ZOPFLI_BUILD_SHARED OFF CACHE BOOL "" FORCE)
set(ZOPFLI_BUILD_INSTALL OFF CACHE BOOL "" FORCE)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)
add_subdirectory(../zopfli zopfli EXCLUDE_FROM_ALL)
add_library(ConvertAvifNative SHARED zopflipng_bridge.cpp)
target_link_libraries(ConvertAvifNative PRIVATE libzopflipng)