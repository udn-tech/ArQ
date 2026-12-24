# ArQ: keep the paths of the build machine (folders with the user name) out of the __FILE__ strings in the binaries
# build.bat passes -DCMAKE_PROJECT_INCLUDE=<this file> -DARQ_STRIP_ROOT=<work folder> (with / separators).
# It is read at every project(), so the options are added only the first time (subfolders inherit them).
# cl (C) cuts the prefix with /d1trimfile; icx (C++, SYCL) replaces <work folder> with . by -ffile-prefix-map.
# Both / and \ forms are passed, so either separator works. package.ps1 stops if a path is left.
if(ARQ_STRIP_ROOT AND NOT ARQ_STRIP_PATHS_ADDED)
  set(ARQ_STRIP_PATHS_ADDED ON)
  string(REPLACE "\\" "/" _arq_fwd "${ARQ_STRIP_ROOT}")
  string(REGEX REPLACE "/+$" "" _arq_fwd "${_arq_fwd}")
  string(REPLACE "/" "\\" _arq_back "${_arq_fwd}")
  add_compile_options(
    "$<$<COMPILE_LANG_AND_ID:C,MSVC>:/d1trimfile:${_arq_back}>"
    "$<$<COMPILE_LANG_AND_ID:C,MSVC>:/d1trimfile:${_arq_fwd}>"
    "$<$<COMPILE_LANG_AND_ID:CXX,IntelLLVM>:/clang:-ffile-prefix-map=${_arq_back}=.>"
    "$<$<COMPILE_LANG_AND_ID:CXX,IntelLLVM>:/clang:-ffile-prefix-map=${_arq_fwd}=.>")
  message(STATUS "ArQ: strip ${_arq_fwd} from __FILE__")
endif()
