// Bake four seamless, unlit masks and their mip chain into the proxy at build time.
// Integer lattice wrapping keeps even warped features continuous across tile edges.
#include <algorithm>
#include <cmath>
#include <cstdint>
#include <fstream>
#include <vector>

static float hash(int x, int y, int period, uint32_t seed) {
    auto wrap = [period](int a) { return unsigned(a) & (period-1); };
    uint32_t n = wrap(x)*0x9e3779b9u + wrap(y)*0x85ebca6bu + seed*0x27d4eb2du;
    n ^= n >> 16; n *= 0x7feb352du; n ^= n >> 15; n *= 0x846ca68bu; n ^= n >> 16;
    return (n >> 8) * (1.f/16777216);
}
static float noise(float x, float y, int n, int seed) {
    x *= n; y *= n;
    int i = int(floorf(x)), j = int(floorf(y));
    auto fade = [](float t) { return t*t*(3-2*t); };
    float u = fade(x-i), v = fade(y-j);
    auto row = [&](int k) { return hash(i,k,n,seed)*(1-u)+hash(i+1,k,n,seed)*u; };
    return row(j)*(1-v)+row(j+1)*v;
}
static float billows(float x, float y, int n) {
    x *= n; y *= n;
    float d = 1.f;
    for(int j=int(floorf(y))-1; j<=int(floorf(y))+1; ++j)
        for(int i=int(floorf(x))-1; i<=int(floorf(x))+1; ++i) {
            float a = i+hash(i,j,n,6)-x, b = j+hash(i,j,n,7)-y;
            d = std::min(d,a*a+b*b);
        }
    return 1-sqrtf(d);
}

int main(int argc, char** argv) {
    if(argc != 3) return 1;
    std::ofstream bin(argv[1],std::ios::binary), rc(argv[2]);
    rc << "101 RCDATA \"" << argv[1] << "\"\n";
    constexpr int size = 1024;
    std::vector<uint8_t> pixels(size*size*4);
    auto unit = [](float v) { return uint8_t(255*std::clamp(v,0.f,1.f)+.5f); };
    for(int j=0;j<size;++j) for(int i=0;i<size;++i) {
        float u = (i+.5f)/size, v = (j+.5f)/size;
        float x = u+.036f*noise(u,v,8,2)+.007f*noise(u,v,32,1);
        float y = v+.034f*noise(u,v,8,3)+.008f*noise(u,v,32,4);
        float f = 0, amp = .51f;
        for(int n=8;n<=512;n*=2,amp*=.5f) f += amp*noise(x,y,n,n);
        float edge = .56f*billows(x,y,32)+.28f*billows(x,y,64)+.16f*billows(x,y,128);
        float curl = v+.055f*noise(u,v,4,9)+.009f*noise(u,v,32,3);
        auto p = pixels.data()+4*(j*size+i); // BGRA
        p[2] = unit(.5f+1.6f*(f-.5f)+.52f*(billows(x,y,16)-.57f)); // cumulus
        p[1] = unit(edge);                                         // erosion
        p[0] = unit(.63f*noise(y,x,16,5)+.37f*f);                 // middle sheet
        p[3] = unit(.45f*noise(u,curl*8,16,8)+.3f*noise(u,curl*8,32,2)+.25f*noise(x,y,8,7));
    }
    for(int n=size;n;n/=2) {
        bin.write(reinterpret_cast<const char*>(pixels.data()),n*n*4);
        for(int y=0;y<n/2;++y) for(int x=0;x<n/2;++x) for(int c=0;c<4;++c) {
            const auto p = pixels.data()+8*(y*n+x)+c;
            pixels[4*(y*(n/2)+x)+c] = uint8_t((p[0]+p[4]+p[4*n]+p[4*n+4]+2)/4);
        }
    }
    return bin.good() && rc.good() ? 0 : 1;
}
