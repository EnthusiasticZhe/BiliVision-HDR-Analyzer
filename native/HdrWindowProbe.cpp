// One frame from the analyzer's own HWND only. No desktop fallback or image file.
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <dxgi.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <cstdio>
#include <vector>
#include <io.h>
#include <fcntl.h>
using namespace winrt;
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;
using namespace winrt::Windows::Graphics::DirectX::Direct3D11;
using Access = ::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess;

static bool owns(HWND hwnd, DWORD pid){
    DWORD owner=0;
    if(!IsWindowVisible(hwnd)||IsIconic(hwnd)||!GetWindowThreadProcessId(hwnd,&owner)||owner!=pid)return false;
    HANDLE p=OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION,FALSE,pid);
    if(!p)return false;
    wchar_t path[1024]{}; DWORD count=_countof(path);
    bool ok=QueryFullProcessImageNameW(p,0,path,&count) && wcsrchr(path,L'\\') &&
        !_wcsicmp(wcsrchr(path,L'\\')+1,L"BiliVision.HDRAnalyzer.exe");
    CloseHandle(p);
    return ok;
}
static void transfer(ID3D11Device* device,ID3D11DeviceContext* context,ID3D11Texture2D* frame,UINT width,UINT height){
    D3D11_TEXTURE2D_DESC desc{};frame->GetDesc(&desc);
    if(desc.Format!=DXGI_FORMAT_R16G16B16A16_FLOAT || desc.Width!=width || desc.Height!=height ||
       !width || !height || (UINT64)width*height>36000000)throw hresult_error(E_INVALIDARG);
    desc.BindFlags=desc.MiscFlags=0;
    desc.Usage=D3D11_USAGE_STAGING;desc.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
    com_ptr<ID3D11Texture2D> staging;
    check_hresult(device->CreateTexture2D(&desc,nullptr,staging.put()));
    context->CopyResource(staging.get(),frame);
    D3D11_MAPPED_SUBRESOURCE map{};
    check_hresult(context->Map(staging.get(),0,D3D11_MAP_READ,0,&map));
    UINT header[]={0x31475248,width,height,(UINT)desc.Format};
    bool ok=fwrite(header,sizeof(header),1,stdout)==1;
    for(UINT i=0;ok && i<height;i++)
        ok=fwrite((BYTE*)map.pData+size_t(i)*map.RowPitch,8,width,stdout)==width;
    context->Unmap(staging.get(),0);
    if(!ok||fflush(stdout))throw hresult_error(E_FAIL);
}
int wmain(int argc,wchar_t** argv){
    try{
        bool test=argc==2&&!wcscmp(argv[1],L"--self-test");
        if(!test && argc!=3)return 1;
        HWND hwnd=test?nullptr:(HWND)wcstoull(argv[1],nullptr,10);
        DWORD pid=test?0:wcstoul(argv[2],nullptr,10);
        if(!test&&!owns(hwnd,pid))return 2;
        init_apartment(apartment_type::multi_threaded);
        _setmode(_fileno(stdout),_O_BINARY);
        com_ptr<ID3D11Device> device;
        com_ptr<ID3D11DeviceContext> context;
        check_hresult(D3D11CreateDevice(nullptr,test?D3D_DRIVER_TYPE_WARP:D3D_DRIVER_TYPE_HARDWARE,
            nullptr,D3D11_CREATE_DEVICE_BGRA_SUPPORT,nullptr,0,D3D11_SDK_VERSION,device.put(),nullptr,context.put()));
        if(test){
            // Half floats 0.5, 1, 2, 4 in equal-area bands (40,80,160,320 cd/m²).
            D3D11_TEXTURE2D_DESC d{};
            d.Width=320;d.Height=180;d.ArraySize=d.MipLevels=d.SampleDesc.Count=1;
            d.Format=DXGI_FORMAT_R16G16B16A16_FLOAT;
            std::vector<UINT16> pixels;
            for(UINT i=0;i<d.Width*d.Height;i++){
                UINT16 y=UINT16(0x3800+(i%d.Width/80)*0x400);
                pixels.insert(pixels.end(),{y,y,y,0x3c00});
            }
            D3D11_SUBRESOURCE_DATA data{pixels.data(),d.Width*8,0};
            com_ptr<ID3D11Texture2D> testTexture;
            check_hresult(device->CreateTexture2D(&d,&data,testTexture.put()));
            transfer(device.get(),context.get(),testTexture.get(),d.Width,d.Height);
            return 0;
        }
        if(!GraphicsCaptureSession::IsSupported())return 3;
        auto factory=get_activation_factory<GraphicsCaptureItem,IGraphicsCaptureItemInterop>();
        GraphicsCaptureItem item{nullptr};
        check_hresult(factory->CreateForWindow(hwnd,guid_of<GraphicsCaptureItem>(),put_abi(item)));
        com_ptr<::IInspectable> abi;
        check_hresult(CreateDirect3D11DeviceFromDXGIDevice(device.as<IDXGIDevice>().get(),abi.put()));
        auto pool=Direct3D11CaptureFramePool::CreateFreeThreaded(abi.as<IDirect3DDevice>(),
            DirectXPixelFormat::R16G16B16A16Float,2,item.Size());
        auto session=pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled(false);
        session.StartCapture();
        int status=4;
        for(int i=0;i<500;i++){
            auto frame=pool.TryGetNextFrame();
            if(!frame){Sleep(10);continue;}
            if(!owns(hwnd,pid))return 2;
            auto size=frame.ContentSize();
            com_ptr<ID3D11Texture2D> texture;
            check_hresult(frame.Surface().as<Access>()->GetInterface(__uuidof(ID3D11Texture2D),texture.put_void()));
            transfer(device.get(),context.get(),texture.get(),size.Width,size.Height);
            frame.Close();status=0;break;
        }
        session.Close();pool.Close();
        return status;
    }catch(hresult_error const& e){fprintf(stderr,"HRESULT=0x%08X\n",(unsigned)e.code().value);return 5;}
    catch(...){return 6;}
}
