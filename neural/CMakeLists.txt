# Built with the 64-bit launcher components. The NVIDIA runtime is always player-supplied.
add_executable(rFactor1VR-neural main.cpp neural.cpp still.cpp)
target_compile_features(rFactor1VR-neural PRIVATE cxx_std_20)
target_compile_definitions(rFactor1VR-neural PRIVATE WIN32_LEAN_AND_MEAN NOMINMAX)
target_compile_options(rFactor1VR-neural PRIVATE /W4 /EHsc)
target_link_libraries(rFactor1VR-neural PRIVATE d3d11 d3d12 dxgi d3dcompiler bcrypt windowscodecs ole32)
# MIT caller shim (ComfyUI-DLSS5-NR, pinned commit 41dcdfa). See THIRD_PARTY_NOTICES.md.
add_library(rf1vr-nr-caller SHARED third_party/nr-caller/caller_shim.cpp)
set_target_properties(rf1vr-nr-caller PROPERTIES OUTPUT_NAME "nvngx.dll_rfactor1vr")
add_dependencies(rFactor1VR-neural rf1vr-nr-caller)
