#include <d3d11.h>
#include <dxgi1_3.h>
#include <microsoft.ui.xaml.media.dxinterop.h>
#include <wrl/client.h>
#include <memory>
#include "stage.h"
#include "model.h"
#include "shade.h"

using Microsoft::WRL::ComPtr;

static void check(HRESULT result)
{
    if (FAILED(result)) throw result;
}

struct Scene
{
    ComPtr<ISwapChainPanelNative> panel;
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<IDXGISwapChain2> chain;
    ComPtr<ID3D11Texture2D> buffer, color;
    ComPtr<ID3D11RenderTargetView> target;
    ComPtr<ID3D11DepthStencilView> depth;
    ComPtr<ID3D11VertexShader> stage, model;
    ComPtr<ID3D11PixelShader> shade;
    ComPtr<ID3D11Buffer> vertices, uniforms;
    ComPtr<ID3D11InputLayout> layout;
    ComPtr<ID3D11RasterizerState> raster;
    UINT count = 0;
    static constexpr DXGI_FORMAT format = DXGI_FORMAT_B8G8R8A8_UNORM;

    void initialize(IUnknown* control, const void* data, UINT vertexCount, UINT width, UINT height, float scale)
    {
        check(control->QueryInterface(IID_PPV_ARGS(&panel)));
        D3D_FEATURE_LEVEL level = D3D_FEATURE_LEVEL_11_0;
        check(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                                &level, 1, D3D11_SDK_VERSION, &device, nullptr, &context));
        ComPtr<IDXGIDevice1> dxgi;
        ComPtr<IDXGIAdapter> adapter;
        ComPtr<IDXGIFactory2> factory;
        check(device.As(&dxgi));
        check(dxgi->GetAdapter(&adapter));
        check(adapter->GetParent(IID_PPV_ARGS(&factory)));
        DXGI_SWAP_CHAIN_DESC1 swap{};
        swap.Width = width;
        swap.Height = height;
        swap.Format = format;
        swap.SampleDesc.Count = 1;
        swap.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
        swap.BufferCount = 2;
        swap.SwapEffect = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL;
        swap.Scaling = DXGI_SCALING_STRETCH;
        swap.AlphaMode = DXGI_ALPHA_MODE_IGNORE;
        ComPtr<IDXGISwapChain1> swapChain;
        check(factory->CreateSwapChainForComposition(device.Get(), &swap, nullptr, &swapChain));
        check(swapChain.As(&chain));
        check(device->CreateVertexShader(stageCode, sizeof(stageCode), nullptr, &stage));
        check(device->CreateVertexShader(modelCode, sizeof(modelCode), nullptr, &model));
        check(device->CreatePixelShader(shadeCode, sizeof(shadeCode), nullptr, &shade));
        D3D11_INPUT_ELEMENT_DESC attributes[] = {
            {"POSITION", 0, DXGI_FORMAT_R32G32B32_FLOAT, 0, 0, D3D11_INPUT_PER_VERTEX_DATA, 0},
            {"NORMAL", 0, DXGI_FORMAT_R32G32B32_FLOAT, 0, 12, D3D11_INPUT_PER_VERTEX_DATA, 0},
            {"COLOR", 0, DXGI_FORMAT_R32G32B32_FLOAT, 0, 24, D3D11_INPUT_PER_VERTEX_DATA, 0},
            {"TEXCOORD", 0, DXGI_FORMAT_R32G32B32A32_FLOAT, 0, 36, D3D11_INPUT_PER_VERTEX_DATA, 0},
            {"TEXCOORD", 1, DXGI_FORMAT_R32G32_FLOAT, 0, 52, D3D11_INPUT_PER_VERTEX_DATA, 0}
        };
        check(device->CreateInputLayout(attributes, ARRAYSIZE(attributes), modelCode, sizeof(modelCode), &layout));
        count = vertexCount;
        D3D11_BUFFER_DESC mesh{ count * 60, D3D11_USAGE_IMMUTABLE, D3D11_BIND_VERTEX_BUFFER };
        D3D11_SUBRESOURCE_DATA source{ data };
        check(device->CreateBuffer(&mesh, &source, &vertices));
        D3D11_BUFFER_DESC frame{ 10 * 16, D3D11_USAGE_DEFAULT, D3D11_BIND_CONSTANT_BUFFER };
        check(device->CreateBuffer(&frame, nullptr, &uniforms));
        D3D11_RASTERIZER_DESC state{};
        state.FillMode = D3D11_FILL_SOLID;
        state.CullMode = D3D11_CULL_NONE;
        state.DepthClipEnable = TRUE;
        state.MultisampleEnable = TRUE;
        check(device->CreateRasterizerState(&state, &raster));
        resize(width, height, scale);
        check(panel->SetSwapChain(chain.Get()));
    }

    void resize(UINT width, UINT height, float scale)
    {
        context->OMSetRenderTargets(0, nullptr, nullptr);
        target.Reset();
        depth.Reset();
        buffer.Reset();
        color.Reset();
        check(chain->ResizeBuffers(2, width, height, format, 0));
        DXGI_MATRIX_3X2_F matrix{ 1/scale, 0, 0, 1/scale, 0, 0 };
        check(chain->SetMatrixTransform(&matrix));
        check(chain->GetBuffer(0, IID_PPV_ARGS(&buffer)));
        D3D11_TEXTURE2D_DESC desc{};
        desc.Width = width;
        desc.Height = height;
        desc.MipLevels = desc.ArraySize = 1;
        desc.Format = format;
        desc.SampleDesc.Count = 4;
        desc.BindFlags = D3D11_BIND_RENDER_TARGET;
        check(device->CreateTexture2D(&desc, nullptr, &color));
        check(device->CreateRenderTargetView(color.Get(), nullptr, &target));
        desc.Format = DXGI_FORMAT_D24_UNORM_S8_UINT;
        desc.BindFlags = D3D11_BIND_DEPTH_STENCIL;
        ComPtr<ID3D11Texture2D> depthBuffer;
        check(device->CreateTexture2D(&desc, nullptr, &depthBuffer));
        check(device->CreateDepthStencilView(depthBuffer.Get(), nullptr, &depth));
        D3D11_VIEWPORT viewport{ 0, 0, float(width), float(height), 0, 1 };
        context->RSSetViewports(1, &viewport);
    }

    HRESULT draw(const void* values)
    {
        context->UpdateSubresource(uniforms.Get(), 0, nullptr, values, 0, 0);
        context->OMSetRenderTargets(1, target.GetAddressOf(), depth.Get());
        context->ClearDepthStencilView(depth.Get(), D3D11_CLEAR_DEPTH, 1, 0);
        context->RSSetState(raster.Get());
        context->VSSetConstantBuffers(0, 1, uniforms.GetAddressOf());
        context->PSSetConstantBuffers(0, 1, uniforms.GetAddressOf());
        context->PSSetShader(shade.Get(), nullptr, 0);
        context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        context->VSSetShader(stage.Get(), nullptr, 0);
        context->Draw(3, 0);
        UINT stride = 60, offset = 0;
        context->IASetInputLayout(layout.Get());
        context->IASetVertexBuffers(0, 1, vertices.GetAddressOf(), &stride, &offset);
        context->VSSetShader(model.Get(), nullptr, 0);
        context->Draw(count, 0);
        context->ResolveSubresource(buffer.Get(), 0, color.Get(), 0, format);
        auto result = chain->Present(0, DXGI_PRESENT_DO_NOT_WAIT);
        return result == DXGI_ERROR_WAS_STILL_DRAWING ? S_FALSE : result;
    }
};

#define API extern "C" __declspec(dllexport)
API HRESULT CreateScene(IUnknown* panel, const void* mesh, UINT count, UINT width, UINT height, float scale, Scene** result)
{
    try {
        auto scene = std::make_unique<Scene>();
        scene->initialize(panel, mesh, count, width, height, scale);
        *result = scene.release();
        return S_OK;
    } catch (HRESULT error) { return error; }
      catch (...) { return E_FAIL; }
}

API HRESULT ResizeScene(Scene* scene, UINT width, UINT height, float scale)
{
    try { scene->resize(width, height, scale); return S_OK; }
    catch (HRESULT error) { return error; }
}

API HRESULT DrawScene(Scene* scene, const void* values) { return scene->draw(values); }

API void ReleaseScene(Scene* scene)
{
    scene->panel->SetSwapChain(nullptr);
    delete scene;
}
