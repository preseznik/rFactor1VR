cmake_minimum_required(VERSION 3.24)
project(rFactor1VRDrivingInput LANGUAGES CXX)
# The launcher's controller reader (driving_input.dll): 64-bit, like the launcher. tools/build.ps1
# builds it apart from the 32-bit renderer.
if(NOT WIN32 OR NOT MSVC OR NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
    message(FATAL_ERROR "driving_input.dll is built with MSVC for x64 (the launcher is 64-bit).")
endif()
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded")
set(CMAKE_RUNTIME_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/bin")
add_library(driving_input SHARED driving_input.cpp)
target_compile_features(driving_input PRIVATE cxx_std_20)
target_compile_definitions(driving_input PRIVATE UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX)
target_compile_options(driving_input PRIVATE /W4 /EHsc)
target_link_libraries(driving_input PRIVATE dinput8 dxguid ole32 xinput)
# The optional desktop renderer helper needs the same x64 toolchain as the controller reader.
add_subdirectory(../neural "${CMAKE_BINARY_DIR}/neural")
