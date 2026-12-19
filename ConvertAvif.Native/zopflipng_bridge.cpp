#include "zopflipng_lib.h"
#include <cstdlib>
#include <string>
#include <vector>

#ifdef _WIN32
#define EXPORT extern "C" __declspec(dllexport)
#else
#define EXPORT extern "C" __attribute__((visibility("default")))
#endif

EXPORT int OptimizePng(const unsigned char* input, size_t input_size,
                       const char* chunks, unsigned char** output, size_t* output_size) {
  *output = nullptr;
  *output_size = 0;
  try {
    std::vector<std::string> names;
    std::string list(chunks);
    for (size_t start = 0; start < list.size();) {
      size_t end = list.find(',', start);
      names.push_back(list.substr(start, end - start));
      if (end == std::string::npos) break;
      start = end + 1;
    }
    std::vector<char*> pointers;
    for (auto& name : names) pointers.push_back(&name[0]);
    CZopfliPNGOptions options;
    CZopfliPNGSetDefaults(&options);
    options.keepchunks = pointers.data();
    options.num_keepchunks = static_cast<int>(pointers.size());
    return CZopfliPNGOptimize(input, input_size, &options, 0, output, output_size);
  } catch (...) {
    std::free(*output);
    *output = nullptr;
    *output_size = 0;
    return -1;
  }
}

EXPORT void FreePng(unsigned char* data) { std::free(data); }