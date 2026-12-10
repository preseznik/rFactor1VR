cmake_minimum_required(VERSION 3.24)
project(rFactor1VR LANGUAGES C CXX)

if(NOT WIN32 OR NOT MSVC OR NOT CMAKE_SIZEOF_VOID_P EQUAL 4)
  message(FATAL_ERROR "rFactor1VR native components require MSVC Win32 (rFactor.exe is 32-bit)")
endif()
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
set(CMAKE_RUNTIME_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/bin")
find_package(Python3 REQUIRED COMPONENTS Interpreter)
add_subdirectory(.deps/minhook EXCLUDE_FROM_ALL)
set(BUILD_TESTS OFF CACHE BOOL "" FORCE)
set(BUILD_API_LAYERS OFF CACHE BOOL "" FORCE)
set(BUILD_CONFORMANCE_TESTS OFF CACHE BOOL "" FORCE)
set(BUILD_LOADER ON CACHE BOOL "" FORCE)
set(DYNAMIC_LOADER OFF CACHE BOOL "" FORCE)
add_subdirectory(.deps/OpenXR-SDK EXCLUDE_FROM_ALL)
set_property(TARGET openxr_loader PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

# Forwarders for every export of the 32-bit system d3d9.dll, by name or by ordinal.
execute_process(COMMAND "${Python3_EXECUTABLE}" "${CMAKE_SOURCE_DIR}/tools/generate_exports.py"
  "$ENV{WINDIR}/SysWOW64/d3d9.dll" "${CMAKE_BINARY_DIR}"
  COMMAND_ERROR_IS_FATAL ANY)
set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS tools/generate_exports.py)

# The proxy must never import from d3d9.dll itself (it *is* d3d9.dll): no d3d9.lib.
add_library(d3d9 SHARED src/proxy.cpp src/chase_camera.cpp src/host.cpp src/session_file.cpp src/early_watch.cpp src/crash_watch.cpp src/game_start.cpp src/d3dx_hooks.cpp src/d3d9_trace.cpp src/vr_screen.cpp
    src/stereo.cpp src/window_focus.cpp src/resource_watch.cpp src/seat_panel.cpp src/seat_panel_paint.cpp src/input_filter.cpp src/pad_rumble.cpp src/video_mode.cpp src/perf_watch.cpp
  src/vtable_slots.c "${CMAKE_BINARY_DIR}/exports.def")
target_include_directories(d3d9 PRIVATE src "${CMAKE_BINARY_DIR}")
# Compile once with the Windows SDK. Desktop sessions need no runtime shader compiler.
find_program(RF1VR_FXC fxc REQUIRED)
target_sources(d3d9 PRIVATE src/filters.cpp src/neural.cpp src/desktop_bridge.cpp src/depth_probe.cpp)
foreach(entry IN ITEMS Meter Adapt Highlights Blur Grade)
  set(header "${CMAKE_CURRENT_BINARY_DIR}/filter_${entry}.h")
  add_custom_command(OUTPUT "${header}"
    COMMAND "${RF1VR_FXC}" /nologo /O3 /T ps_3_0 /E ${entry} /Vn filter${entry} /Fh "${header}" "${CMAKE_CURRENT_SOURCE_DIR}/src/filters.hlsl"
    DEPENDS src/filters.hlsl VERBATIM)
  target_sources(d3d9 PRIVATE "${header}")
endforeach()
target_compile_definitions(d3d9 PRIVATE WIN32_LEAN_AND_MEAN NOMINMAX)
target_compile_options(d3d9 PRIVATE $<$<COMPILE_LANGUAGE:CXX>:/W4 /EHsc>)
target_link_libraries(d3d9 PRIVATE minhook bcrypt shell32 ole32 openxr_loader d3d12.lib d3d11.lib dxgi.lib dxguid.lib d3dcompiler.lib gdiplus.lib delayimp.lib)
# VR and opt-in desktop neural rendering use these. Ordinary desktop runs do not.
target_link_options(d3d9 PRIVATE /DELAYLOAD:d3d12.dll /DELAYLOAD:d3d11.dll /DELAYLOAD:dxgi.dll /DELAYLOAD:d3dcompiler_47.dll /DELAYLOAD:gdiplus.dll)

# Local development tests (tests/ is not published).
if(EXISTS "${CMAKE_SOURCE_DIR}/tests/native")
  add_executable(proxy_smoke tests/native/proxy_smoke.cpp)
  target_compile_definitions(proxy_smoke PRIVATE WIN32_LEAN_AND_MEAN NOMINMAX UNICODE _UNICODE)
  target_compile_options(proxy_smoke PRIVATE /W4 /EHsc)
  target_link_libraries(proxy_smoke PRIVATE user32)
  # Optional local diagnostics, never in a published or packaged build (off by default).
  include(tests/native/local.cmake OPTIONAL)
endif()
