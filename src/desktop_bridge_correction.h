#pragma once
#include "desktop_bridge.h"
#include <d3dcompiler.h>
#include <cstring>

namespace rf1vr::neural {

// The keyed pair is only readable while we own both locks. Open-rFactor may
// retain a local copy for the presents that occur while the helper is busy.
struct DesktopBridge::Correction {
    static constexpr char shader[]=R"(
        Texture2D<float4> scene : register(t0);
        Texture2D<float4> previous : register(t1);
        Texture2D<float4> processed : register(t2);
        Texture2D<float> continuity : register(t3);
        float4 VS(uint id:SV_VertexID):SV_Position {
            return float4(float2((id<<1)&2,id&2)*float2(2,-2)+float2(-1,1),0,1);
        }
        float difference(int3 p) {
            float3 e=abs(scene.Load(p).rgb-previous.Load(p).rgb);
            return max(e.x,max(e.y,e.z));
        }
        // Reject a cut even at pixels that happen to match across two different views.
        float CutPS():SV_Target {
            uint w,h;
            scene.GetDimensions(w,h);
            float changed=0;
            [unroll] for(int y=0;y<6;++y) [unroll] for(int x=0;x<8;++x) {
                int2 p=int2((float2(x,y)+0.5)*float2(w,h)/float2(8,6));
                changed+=smoothstep(0.08,0.20,difference(int3(p,0)));
            }
            return 1-smoothstep(0.25,0.50,changed/48);
        }
        float4 ApplyPS(float4 position:SV_Position):SV_Target {
            int3 p=int3(int2(position.xy),0);
            float4 current=scene.Load(p);
            float3 prior=previous.Load(p).rgb;
            float3 e=abs(current.rgb-prior);
            float motion=max(e.x,max(e.y,e.z));
            // Check the neighbourhood too so a moving edge cannot leave its outline behind.
            motion=max(motion,max(difference(p+int3(1,1,0)),difference(p-int3(1,1,0))));
            motion=max(motion,max(difference(p+int3(-1,1,0)),difference(p-int3(-1,1,0))));
            float confidence=continuity.Load(int3(0,0,0))*(1-smoothstep(3.0/255,22.0/255,motion));
            return float4(saturate(current.rgb+confidence*(processed.Load(p).rgb-prior)),current.a);
        })";

    Microsoft::WRL::ComPtr<ID3D11Texture2D> scratch,mask;
    Microsoft::WRL::ComPtr<ID3D11RenderTargetView> target,cut;
    Microsoft::WRL::ComPtr<ID3D11ShaderResourceView> views[4];
    Microsoft::WRL::ComPtr<ID3D11Texture2D> history[2];
    Microsoft::WRL::ComPtr<ID3D11ShaderResourceView> historyViews[2];
    uint32_t historyFrame{};
    ULONGLONG historyTime{};
    Microsoft::WRL::ComPtr<ID3D11VertexShader> vs;
    Microsoft::WRL::ComPtr<ID3D11PixelShader> cutPS,applyPS;
    D3D11_VIEWPORT viewport{};

    bool Init(ID3D11Device* device,ID3D11Texture2D* frame,ID3D11Texture2D* input,ID3D11Texture2D* output,bool retain) {
        D3D11_TEXTURE2D_DESC d{};
        frame->GetDesc(&d);
        viewport={0,0,float(d.Width),float(d.Height),0,1};
        d.BindFlags=D3D11_BIND_RENDER_TARGET;
        d.MiscFlags=0;
        if(FAILED(device->CreateTexture2D(&d,nullptr,&scratch)) ||
           FAILED(device->CreateRenderTargetView(scratch.Get(),nullptr,&target))) return false;
        if (retain) {
            d.BindFlags=D3D11_BIND_SHADER_RESOURCE;
            for (int i=0;i<2;++i)
                if (FAILED(device->CreateTexture2D(&d,nullptr,&history[i])) ||
                    FAILED(device->CreateShaderResourceView(history[i].Get(),nullptr,&historyViews[i]))) return false;
        }
        d.Width=d.Height=1;
        d.Format=DXGI_FORMAT_R8_UNORM;
        d.BindFlags=D3D11_BIND_RENDER_TARGET|D3D11_BIND_SHADER_RESOURCE;
        if(FAILED(device->CreateTexture2D(&d,nullptr,&mask)) ||
           FAILED(device->CreateRenderTargetView(mask.Get(),nullptr,&cut))) return false;
        ID3D11Texture2D* textures[]{frame,input,output,mask.Get()};
        for(int i=0;i<4;++i)
            if(FAILED(device->CreateShaderResourceView(textures[i],nullptr,&views[i]))) return false;
        auto compile=[](const char* entry,const char* profile,ID3DBlob** blob) {
            return SUCCEEDED(D3DCompile(shader,sizeof shader-1,"rf1vr_neural",nullptr,nullptr,entry,profile,
                                        D3DCOMPILE_OPTIMIZATION_LEVEL3,0,blob,nullptr));
        };
        Microsoft::WRL::ComPtr<ID3DBlob> v,c,a;
        return compile("VS","vs_5_0",&v) && compile("CutPS","ps_5_0",&c) && compile("ApplyPS","ps_5_0",&a) &&
            SUCCEEDED(device->CreateVertexShader(v->GetBufferPointer(),v->GetBufferSize(),nullptr,&vs)) &&
            SUCCEEDED(device->CreatePixelShader(c->GetBufferPointer(),c->GetBufferSize(),nullptr,&cutPS)) &&
            SUCCEEDED(device->CreatePixelShader(a->GetBufferPointer(),a->GetBufferSize(),nullptr,&applyPS));
    }

    void Remember(ID3D11DeviceContext* context,ID3D11Texture2D* input,ID3D11Texture2D* output,uint32_t frame,ULONGLONG time) {
        context->CopyResource(history[0].Get(),input);
        context->CopyResource(history[1].Get(),output);
        historyFrame=frame;
        historyTime=time;
    }

    void Draw(ID3D11DeviceContext* context,bool previousPair=false) {
        // This immediate context belongs exclusively to the bridge.
        context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        context->VSSetShader(vs.Get(),nullptr,0);
        const D3D11_VIEWPORT pixel{0,0,1,1,0,1};
        ID3D11ShaderResourceView* inputs[]{views[0].Get(),previousPair?historyViews[0].Get():views[1].Get(),
                                          previousPair?historyViews[1].Get():views[2].Get(),views[3].Get()};
        context->PSSetShaderResources(0,2,inputs);
        context->RSSetViewports(1,&pixel);
        context->OMSetRenderTargets(1,cut.GetAddressOf(),nullptr);
        context->PSSetShader(cutPS.Get(),nullptr,0);
        context->Draw(3,0);
        context->OMSetRenderTargets(1,target.GetAddressOf(),nullptr);
        context->PSSetShaderResources(2,2,inputs+2);
        context->RSSetViewports(1,&viewport);
        context->PSSetShader(applyPS.Get(),nullptr,0);
        context->Draw(3,0);
        ID3D11ShaderResourceView* none[4]{};
        context->PSSetShaderResources(0,4,none);
        context->OMSetRenderTargets(0,nullptr,nullptr);
    }
};

} // namespace rf1vr::neural
