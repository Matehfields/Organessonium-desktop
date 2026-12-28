#if defined(__AVX__) || defined(__AVX2__) || defined(__AVX512F__)
#error The desktop backend host must run without AVX.
#endif

#include <node_api.h>
#include <windows.h>
#include <cstdint>
#include <string>

using RunApp = std::int32_t(__cdecl *)(int, const wchar_t**, const wchar_t*, const wchar_t*, const wchar_t*);

static napi_value Fail(napi_env env, const char* message)
{
    napi_throw_error(env, nullptr, message);
    return nullptr;
}

static napi_value Run(napi_env env, napi_callback_info info)
{
    size_t count = 1;
    napi_value args[1];
    size_t length = 0;
    if (napi_get_cb_info(env, info, &count, args, nullptr, nullptr) != napi_ok || count != 1 ||
        napi_get_value_string_utf16(env, args[0], nullptr, 0, &length) != napi_ok || length == 0)
        return Fail(env, "O caminho do backend está ausente.");

    std::u16string buffer(length + 1, u'\0');
    if (napi_get_value_string_utf16(env, args[0], buffer.data(), buffer.size(), &length) != napi_ok)
        return Fail(env, "O caminho do backend é inválido.");
    const std::wstring host(buffer.begin(), buffer.begin() + length);
    const auto separator = host.find_last_of(L"\\/");
    const auto extension = host.find_last_of(L'.');
    if (separator == std::wstring::npos || extension == std::wstring::npos || extension < separator)
        return Fail(env, "O caminho do backend é inválido.");

    const auto root = host.substr(0, separator + 1);
    const auto assembly = host.substr(0, extension) + L".dll";
    const auto runtime = LoadLibraryExW((root + L"hostfxr.dll").c_str(), nullptr,
        LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!runtime) return Fail(env, "O runtime .NET está indisponível.");
    const auto entry = reinterpret_cast<RunApp>(GetProcAddress(runtime, "hostfxr_main_startupinfo"));
    if (!entry) return Fail(env, "O runtime .NET não tem um ponto de entrada compatível.");

    // The .NET application owns the inherited standard pipes until it exits.
    const wchar_t* argv[] = {host.c_str()};
    const auto exitCode = entry(1, argv, host.c_str(), root.c_str(), assembly.c_str());
    napi_value result;
    napi_create_int32(env, exitCode, &result);
    return result;
}

static napi_value Initialize(napi_env env, napi_value exports)
{
    napi_value run;
    napi_create_function(env, "run", NAPI_AUTO_LENGTH, Run, nullptr, &run);
    napi_set_named_property(env, exports, "run", run);
    return exports;
}

NAPI_MODULE(NODE_GYP_MODULE_NAME, Initialize)
