#include <windows.h>
#include <d3d11.h>
#include <dwmapi.h>
#include <dxgi1_2.h>
#include <wrl/client.h>
#include <cstring>
#include <memory>

using Microsoft::WRL::ComPtr;

namespace {
struct DesktopProbe {
    ComPtr<IDXGIOutputDuplication> duplication;
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<ID3D11Texture2D> crop;
    D3D11_BOX region;
    UINT width;
    UINT height;
};
}

extern "C" __declspec(dllexport) HRESULT OpenDesktopProbe(
    int x, int y, int width, int height, DesktopProbe** result)
{
    if (!result || width <= 0 || height <= 0 || width > 4096 || height > 4096)
        return E_INVALIDARG;
    *result = nullptr;

    ComPtr<IDXGIFactory1> factory;
    HRESULT status = CreateDXGIFactory1(IID_PPV_ARGS(&factory));
    if (FAILED(status))
        return status;

    ComPtr<IDXGIAdapter1> adapter;
    for (UINT adapterIndex = 0; factory->EnumAdapters1(adapterIndex, &adapter) == S_OK; ++adapterIndex) {
        ComPtr<IDXGIOutput> output;
        for (UINT outputIndex = 0; adapter->EnumOutputs(outputIndex, &output) == S_OK; ++outputIndex) {
            DXGI_OUTPUT_DESC desc{};
            if (FAILED(output->GetDesc(&desc)) || !desc.AttachedToDesktop)
                continue;
            const RECT& display = desc.DesktopCoordinates;
            if (x < display.left || y < display.top || x + width > display.right || y + height > display.bottom)
                continue;
            if (desc.Rotation != DXGI_MODE_ROTATION_IDENTITY)
                return DXGI_ERROR_UNSUPPORTED;

            std::unique_ptr<DesktopProbe> probe(new (std::nothrow) DesktopProbe{});
            if (!probe)
                return E_OUTOFMEMORY;
            ComPtr<ID3D11Device> device;
            status = D3D11CreateDevice(adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr,
                D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION, &device, nullptr, &probe->context);
            if (FAILED(status))
                return status;
            ComPtr<IDXGIOutput1> output1;
            status = output.As(&output1);
            if (FAILED(status))
                return status;
            status = output1->DuplicateOutput(device.Get(), &probe->duplication);
            if (FAILED(status))
                return status;

            probe->width = static_cast<UINT>(width);
            probe->height = static_cast<UINT>(height);
            probe->region = { static_cast<UINT>(x - display.left), static_cast<UINT>(y - display.top), 0,
                static_cast<UINT>(x + width - display.left), static_cast<UINT>(y + height - display.top), 1 };
            D3D11_TEXTURE2D_DESC crop{};
            crop.Width = probe->width;
            crop.Height = probe->height;
            crop.MipLevels = crop.ArraySize = 1;
            crop.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
            crop.SampleDesc.Count = 1;
            crop.Usage = D3D11_USAGE_STAGING;
            crop.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
            status = device->CreateTexture2D(&crop, nullptr, &probe->crop);
            if (FAILED(status))
                return status;
            *result = probe.release();
            return S_OK;
        }
    }
    return DXGI_ERROR_NOT_FOUND;
}

extern "C" __declspec(dllexport) HRESULT ReadDesktopFrame(
    DesktopProbe* probe, BYTE* pixels, UINT length, LONGLONG* present, UINT* accumulated)
{
    if (!probe || !pixels || length != probe->width * probe->height * 4 || !present || !accumulated)
        return E_INVALIDARG;
    DXGI_OUTDUPL_FRAME_INFO info{};
    ComPtr<IDXGIResource> resource;
    HRESULT status = probe->duplication->AcquireNextFrame(25, &info, &resource);
    if (status == DXGI_ERROR_WAIT_TIMEOUT)
        return S_FALSE;
    if (FAILED(status))
        return status;

    *present = info.LastPresentTime.QuadPart;
    *accumulated = info.AccumulatedFrames;
    ComPtr<ID3D11Texture2D> desktop;
    status = *present == 0 ? S_FALSE : resource.As(&desktop);
    if (status == S_OK) {
        probe->context->CopySubresourceRegion(probe->crop.Get(), 0, 0, 0, 0, desktop.Get(), 0, &probe->region);
        D3D11_MAPPED_SUBRESOURCE mapped{};
        status = probe->context->Map(probe->crop.Get(), 0, D3D11_MAP_READ, 0, &mapped);
        if (SUCCEEDED(status)) {
            for (UINT row = 0; row < probe->height; ++row)
                std::memcpy(pixels + row * probe->width * 4,
                    static_cast<BYTE*>(mapped.pData) + row * mapped.RowPitch, probe->width * 4);
            probe->context->Unmap(probe->crop.Get(), 0);
        }
    }
    probe->duplication->ReleaseFrame();
    return status;
}

extern "C" __declspec(dllexport) void CloseDesktopProbe(DesktopProbe* probe)
{
    delete probe;
}

struct CompositionPacing {
    UINT64 refreshTicks, vblank, displayedFrameId, displayedFrameTime, totalRefresh, uniqueDisplayed, dropped, missed;
};

extern "C" __declspec(dllexport) HRESULT ReadCompositionPacing(CompositionPacing* pacing)
{
    DWM_TIMING_INFO timing{};
    timing.cbSize = sizeof(timing);
    HRESULT status = DwmGetCompositionTimingInfo(nullptr, &timing);
    if (SUCCEEDED(status)) {
        *pacing = { timing.qpcRefreshPeriod, timing.qpcVBlank, timing.cFrameDisplayed, timing.qpcFrameDisplayed,
            timing.cRefresh, timing.cFramesDisplayed, timing.cFramesDropped, timing.cFramesMissed };
    }
    return status;
}
