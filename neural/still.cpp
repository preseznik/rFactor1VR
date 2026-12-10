#include "neural.h"
#include <wincodec.h>
#include <wrl/client.h>
#include <stdexcept>
#include <vector>

using Microsoft::WRL::ComPtr;

namespace {
void Check(HRESULT hr,const char* stage) {
    if(FAILED(hr)) throw std::runtime_error(stage);
}

void Save(IWICImagingFactory* factory,const wchar_t* path,BYTE* pixels,UINT width,UINT height) {
    // Encode in memory first. Do not create a visible file until a complete PNG is available.
    ComPtr<IStream> stream;
    Check(CreateStreamOnHGlobal(nullptr,TRUE,&stream),"PNG stream creation failed");
    ComPtr<IWICBitmapEncoder> encoder;
    Check(factory->CreateEncoder(GUID_ContainerFormatPng,nullptr,&encoder),"PNG encoder unavailable");
    Check(encoder->Initialize(stream.Get(),WICBitmapEncoderNoCache),"PNG encoder initialization failed");
    ComPtr<IWICBitmapFrameEncode> frame;
    Check(encoder->CreateNewFrame(&frame,nullptr),"PNG frame unavailable");
    Check(frame->Initialize(nullptr),"PNG initialization failed");
    Check(frame->SetSize(width,height),"PNG dimensions unsupported");
    WICPixelFormatGUID format=GUID_WICPixelFormat32bppBGRA;
    Check(frame->SetPixelFormat(&format),"PNG pixel format unsupported");
    if(format!=GUID_WICPixelFormat32bppBGRA) throw std::runtime_error("PNG format changed");
    Check(frame->WritePixels(height,width*4,width*height*4,pixels),"PNG encoding failed");
    Check(frame->Commit(),"PNG frame commit failed");
    Check(encoder->Commit(),"PNG commit failed");

    STATSTG stat{};
    HGLOBAL memory{};
    Check(stream->Stat(&stat,STATFLAG_NONAME),"PNG stream size unavailable");
    Check(GetHGlobalFromStream(stream.Get(),&memory),"PNG stream inaccessible");
    if(!stat.cbSize.LowPart || stat.cbSize.HighPart) throw std::runtime_error("PNG size unsupported");
    HANDLE file=CreateFileW(path,GENERIC_WRITE|DELETE,0,nullptr,CREATE_NEW,FILE_ATTRIBUTE_NORMAL,nullptr);
    if(file==INVALID_HANDLE_VALUE) throw std::runtime_error("Cannot create PNG. Choose a new, writable filename.");
    DWORD written{};
    void* data=GlobalLock(memory);
    bool ok=data && WriteFile(file,data,stat.cbSize.LowPart,&written,nullptr) && written==stat.cbSize.LowPart;
    if(data) GlobalUnlock(memory);
    if(!ok) {
        FILE_DISPOSITION_INFO remove{TRUE};
        SetFileInformationByHandle(file,FileDispositionInfo,&remove,sizeof remove);
    }
    CloseHandle(file);
    if(!ok) throw std::runtime_error("Could not write the PNG");
}
}

int RunStill(const wchar_t* runtime,const wchar_t* input,const wchar_t* output,
             const rf1vr::bridge::NeuralSettings& settings,FILE* log) {
    if(FAILED(CoInitializeEx(nullptr,COINIT_MULTITHREADED))) return 1;
    int result=1;
    try {
        ComPtr<IWICImagingFactory> factory;
        Check(CoCreateInstance(CLSID_WICImagingFactory,nullptr,CLSCTX_INPROC_SERVER,IID_PPV_ARGS(&factory)),"WIC unavailable");
        ComPtr<IWICBitmapDecoder> decoder;
        Check(factory->CreateDecoderFromFilename(input,nullptr,GENERIC_READ,WICDecodeMetadataCacheOnDemand,&decoder),
              "Cannot open screenshot. Use PNG, BMP, JPEG or TIFF.");
        ComPtr<IWICBitmapFrameDecode> frame;
        Check(decoder->GetFrame(0,&frame),"Cannot decode screenshot");
        UINT width{},height{};
        Check(frame->GetSize(&width,&height),"Unknown screenshot size");
        if(width<64 || height<64 || width>8192 || height>8192)
            throw std::runtime_error("Screenshot dimensions must each be between 64 and 8192 pixels");
        ComPtr<IWICBitmapSource> source;
        Check(WICConvertBitmapSource(GUID_WICPixelFormat32bppBGRA,frame.Get(),&source),"Unsupported pixel format");
        std::vector<BYTE> pixels(width*height*4);
        Check(source->CopyPixels(nullptr,width*4,width*height*4,pixels.data()),"Cannot read screenshot pixels");
        ProcessStill(runtime,pixels.data(),width,height,settings,log);
        Save(factory.Get(),output,pixels.data(),width,height);
        std::fprintf(log,"Saved %ux%u PNG (%s).\n",width,height,runtime?"neural":"transport");
        result=0;
    } catch(const std::exception& error) {
        std::fprintf(log,"Still failed: %s\n",error.what());
    }
    CoUninitialize();
    return result;
}
