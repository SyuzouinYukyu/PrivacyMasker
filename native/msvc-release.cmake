# Loaded after the top-level project() in each of the two Ninja configurations.
if(NOT CMAKE_CURRENT_SOURCE_DIR STREQUAL CMAKE_SOURCE_DIR)
  return()
endif()

if(NOT CMAKE_C_COMPILER_ID STREQUAL "MSVC" OR NOT CMAKE_SIZEOF_VOID_P EQUAL 8
   OR (DEFINED CMAKE_CXX_COMPILER_ID AND NOT CMAKE_CXX_COMPILER_ID STREQUAL "MSVC"))
  message(FATAL_ERROR "Use the MSVC x64 developer shell for this release build.")
endif()

# MSVC 14.44's /d1trimfile strips the matching prefix from __FILE__.
# Keep the slash boundary and accept both spellings emitted by the toolchain.
foreach(root IN ITEMS "${PM_UPSTREAM_ROOT}" "${PM_NATIVE_ROOT}" "${CMAKE_BINARY_DIR}")
  cmake_path(NATIVE_PATH root NORMALIZE native_root)
  add_compile_options("/d1trimfile:${native_root}\\" "/d1trimfile:${root}/")
endforeach()

if(PROJECT_NAME STREQUAL "leptonica")
  # getLeptonicaVersion() uses __DATE__ and __TIME__ on MSVC.
  add_compile_options(/Brepro)
endif()
