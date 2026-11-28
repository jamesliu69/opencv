cmake_minimum_required(VERSION 3.20)
project(WorkbenchVision LANGUAGES CXX)

# 使用工作台建置的 OpenCV package，不從系統下載或修改上游原始碼。
find_package(OpenCV CONFIG REQUIRED)
add_library(WorkbenchVision SHARED vision_bridge.cpp)
foreach(source IN ITEMS aoi_bridge.cpp calibration_bridge.cpp)
    if(EXISTS "${CMAKE_CURRENT_SOURCE_DIR}/${source}")
        target_sources(WorkbenchVision PRIVATE "${source}")
    endif()
endforeach()
target_compile_features(WorkbenchVision PRIVATE cxx_std_17)
target_include_directories(WorkbenchVision PRIVATE ${OpenCV_INCLUDE_DIRS})
target_link_libraries(WorkbenchVision PRIVATE ${OpenCV_LIBS})
if(MSVC)
    # 橋接 DLL 與工作台的 Release 靜態 OpenCV 共用 /MT 設定。
    set_property(TARGET WorkbenchVision PROPERTY MSVC_RUNTIME_LIBRARY MultiThreaded)
    target_compile_options(WorkbenchVision PRIVATE /utf-8 /W4 /EHsc)
endif()
