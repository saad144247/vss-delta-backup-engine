cmake_minimum_required(VERSION 3.20)
project(vss_delta_engine LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

if(MSVC)
    add_compile_options(/W4 /WX /permissive-)
else()
    add_compile_options(-Wall -Wextra -Wpedantic -Werror)
endif()

find_package(OpenSSL REQUIRED)

set(ENGINE_SOURCES
    native/src/block_hasher.cpp
    native/src/change_scanner.cpp
    native/src/engine_cli.cpp
)

if(WIN32)
    list(APPEND ENGINE_SOURCES native/src/snapshot_provider_win32_vss.cpp)
else()
    list(APPEND ENGINE_SOURCES native/src/snapshot_provider_posix.cpp)
endif()

add_executable(vss_delta_engine ${ENGINE_SOURCES})

target_include_directories(vss_delta_engine PRIVATE
    ${CMAKE_CURRENT_SOURCE_DIR}/native/include
)

target_link_libraries(vss_delta_engine PRIVATE
    OpenSSL::Crypto
)

if(WIN32)
    target_compile_definitions(vss_delta_engine PRIVATE _WIN32_WINNT=0x0A00)
    target_link_libraries(vss_delta_engine PRIVATE ole32 vssapi)
endif()

install(TARGETS vss_delta_engine RUNTIME DESTINATION bin)