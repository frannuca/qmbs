cmake_minimum_required(VERSION 3.20)
project(qmbs_kernel VERSION 1.0.0 LANGUAGES CXX)

option(QMBS_BUILD_TESTS "Build native unit tests" ON)
option(QMBS_BUILD_BENCH "Build native benchmark" ON)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)
set(CMAKE_CXX_VISIBILITY_PRESET hidden)
set(CMAKE_VISIBILITY_INLINES_HIDDEN ON)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)

if(NOT CMAKE_BUILD_TYPE AND NOT CMAKE_CONFIGURATION_TYPES)
  set(CMAKE_BUILD_TYPE Release CACHE STRING "Build type" FORCE)
endif()

# Install next to the .NET build inputs: <repo>/artifacts/native (picked up by Qmbs.Kernels.csproj).
if(CMAKE_INSTALL_PREFIX_INITIALIZED_TO_DEFAULT)
  set(CMAKE_INSTALL_PREFIX "${CMAKE_CURRENT_SOURCE_DIR}/../artifacts" CACHE PATH "Install prefix" FORCE)
endif()

find_package(Threads REQUIRED)

add_library(qmbs_kernel SHARED src/kernel.cpp)
target_include_directories(qmbs_kernel PUBLIC
  $<BUILD_INTERFACE:${CMAKE_CURRENT_SOURCE_DIR}/include>
  $<INSTALL_INTERFACE:include>)
target_compile_definitions(qmbs_kernel PRIVATE QMBS_VERSION_STRING="${PROJECT_VERSION}")
target_link_libraries(qmbs_kernel PRIVATE Threads::Threads)

# Numerical parity with the managed kernel: no FMA contraction, no fast-math.
if(MSVC)
  target_compile_options(qmbs_kernel PRIVATE /W4 /fp:precise)
else()
  target_compile_options(qmbs_kernel PRIVATE -Wall -Wextra -Wpedantic -ffp-contract=off -fno-fast-math)
endif()

install(TARGETS qmbs_kernel
  LIBRARY DESTINATION native
  RUNTIME DESTINATION native
  ARCHIVE DESTINATION native/lib)
install(FILES include/qmbs/kernel.h DESTINATION native/include/qmbs)

if(QMBS_BUILD_TESTS)
  enable_testing()
  add_executable(qmbs_kernel_tests tests/kernel_tests.cpp)
  target_link_libraries(qmbs_kernel_tests PRIVATE qmbs_kernel)
  target_include_directories(qmbs_kernel_tests PRIVATE src)
  add_test(NAME qmbs_kernel_tests COMMAND qmbs_kernel_tests)

  # Tutorial: one executable and one ctest entry per concept, e.g. tutorial_05_prepayment_s_curve.
  file(GLOB QMBS_TUTORIALS CONFIGURE_DEPENDS ${CMAKE_CURRENT_SOURCE_DIR}/tests/tutorial/*.cpp)
  foreach(source ${QMBS_TUTORIALS})
    get_filename_component(concept ${source} NAME_WE)
    add_executable(tutorial_${concept} ${source})
    target_link_libraries(tutorial_${concept} PRIVATE qmbs_kernel)
    target_include_directories(tutorial_${concept} PRIVATE src tests)
    add_test(NAME tutorial_${concept} COMMAND tutorial_${concept})
  endforeach()
endif()

if(QMBS_BUILD_BENCH)
  add_executable(qmbs_kernel_bench tests/kernel_bench.cpp)
  target_link_libraries(qmbs_kernel_bench PRIVATE qmbs_kernel)
endif()
