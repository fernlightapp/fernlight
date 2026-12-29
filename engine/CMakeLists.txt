# SPDX-License-Identifier: GPL-3.0-or-later
# Build with MSYS2 UCRT64: cmake -G Ninja -S engine -B <short path> && cmake --build <short path>
cmake_minimum_required(VERSION 3.20)
project(fernlight_engine C CXX)
set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
if(NOT CMAKE_BUILD_TYPE)
  set(CMAKE_BUILD_TYPE RelWithDebInfo)
endif()
get_filename_component(SOURCE_ROOT ${CMAKE_CURRENT_SOURCE_DIR} DIRECTORY)
add_compile_options(-ffile-prefix-map=${SOURCE_ROOT}/=)  # keep the builder's folders out of the result
set(NO_MARCH_NATIVE ON)  # the result must run on other PCs too

set(UXPLAY ${CMAKE_CURRENT_SOURCE_DIR}/../third_party/UxPlay/lib)
foreach(part mdnsd llhttp playfair fairplay_v2)
  add_subdirectory(${UXPLAY}/${part} uxplay/${part})
endforeach()
add_subdirectory(${UXPLAY} uxplay/lib)

find_package(PkgConfig REQUIRED)
pkg_check_modules(GST REQUIRED IMPORTED_TARGET gstreamer-1.0 gstreamer-app-1.0 gstreamer-video-1.0)

add_library(engine SHARED receiver.cpp pipelines.cpp recorder.cpp windows_media.cpp)
set_target_properties(engine PROPERTIES PREFIX "")
target_compile_options(engine PRIVATE -Wall -Wextra)
target_include_directories(engine PRIVATE ${UXPLAY})
target_link_libraries(engine PRIVATE airplay PkgConfig::GST iphlpapi ws2_32 runtimeobject shcore shlwapi ole32 uuid)

add_executable(engine_test engine_test.cpp)
target_link_libraries(engine_test PRIVATE engine ws2_32)
