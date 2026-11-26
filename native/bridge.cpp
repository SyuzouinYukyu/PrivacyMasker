#include <tesseract/baseapi.h>
#include <tesseract/resultiterator.h>
#include <tesseract/ocrclass.h>
#include <leptonica/allheaders.h>
#include <webp/decode.h>
#include <string_view>
#include <vector>

using namespace tesseract;
#define EXPORT extern "C" __declspec(dllexport)
using Cancel = int (*)();

namespace {
struct Models {
    const char* eng;
    int engSize;
    const char* jpn;
    int jpnSize;
};
thread_local const Models* loading = nullptr;

bool ReadModel(const char* filename, std::vector<char>* data) {
    if (!loading) return false;
    std::string_view name(filename);
    if (name.ends_with("/eng.traineddata"))
        data->assign(loading->eng, loading->eng + loading->engSize);
    else if (name.ends_with("/jpn.traineddata"))
        data->assign(loading->jpn, loading->jpn + loading->jpnSize);
    else
        return false;
    return true;
}
}

EXPORT TessBaseAPI* PMCreate() {
    try { return new TessBaseAPI; } catch (...) { return nullptr; }
}
EXPORT void PMDelete(TessBaseAPI* api) { delete api; }

EXPORT int PMInit(TessBaseAPI* api, const char* eng, int engSize, const char* jpn, int jpnSize) {
    const Models models{eng, engSize, jpn, jpnSize};
    loading = &models;
    struct Reset { ~Reset() { loading = nullptr; } } reset;
    try {
        setMsgSeverity(L_SEVERITY_NONE);
        int status = api->Init("privacy-masker-models", 0, "jpn+eng", OEM_LSTM_ONLY,
            nullptr, 0, nullptr, nullptr, false, ReadModel);
        if (status != 0) return status;
        std::vector<std::string> languages;
        api->GetLoadedLanguagesAsVector(&languages);
        if (languages.size() != 2) return -1;
        api->SetVariable("debug_file", "NUL");
        api->SetPageSegMode(PSM_SPARSE_TEXT);
        return 0;
    } catch (...) { return -1; }
}

EXPORT int PMRecognize(TessBaseAPI* api, const unsigned char* data, int width, int height, Cancel cancel) {
    try {
        api->SetImage(data, width, height, 1, width);
        api->SetSourceResolution(150);
        ETEXT_DESC monitor;
        monitor.set_deadline_msecs(120000);
        monitor.cancel_this = &cancel;
        monitor.cancel = [](void* context, int) { return (*static_cast<Cancel*>(context))() != 0; };
        int status = api->Recognize(&monitor);
        return monitor.deadline_exceeded() ? -1 : status;
    } catch (...) { return -1; }
}
EXPORT void PMClear(TessBaseAPI* api) { api->Clear(); }
EXPORT ResultIterator* PMIterator(TessBaseAPI* api) { return api->GetIterator(); }
EXPORT void PMDeleteIterator(ResultIterator* it) { delete it; }
EXPORT int PMBeginning(ResultIterator* it, int level) { return it->IsAtBeginningOf(static_cast<PageIteratorLevel>(level)); }
EXPORT int PMNext(ResultIterator* it) { return it->Next(RIL_SYMBOL); }
EXPORT int PMBounds(ResultIterator* it, int level, int* l, int* t, int* r, int* b) {
    return it->BoundingBox(static_cast<PageIteratorLevel>(level), l, t, r, b);
}
EXPORT float PMConfidence(ResultIterator* it, int level) { return it->Confidence(static_cast<PageIteratorLevel>(level)); }
EXPORT char* PMText(ResultIterator* it, int level) { return it->GetUTF8Text(static_cast<PageIteratorLevel>(level)); }
EXPORT void PMDeleteText(char* text) { delete[] text; }

EXPORT int PMWebPSize(const uint8_t* data, size_t size, int* width, int* height) {
    return WebPGetInfo(data, size, width, height);
}
EXPORT int PMWebPDecode(const uint8_t* data, size_t size, uint8_t* out, size_t capacity, int stride) {
    return WebPDecodeBGRAInto(data, size, out, capacity, stride) != nullptr;
}

