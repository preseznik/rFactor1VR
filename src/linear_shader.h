#pragma once
#include <d3d9.h>
#include <span>

namespace rf1vr::hdr {
// The game's legacy pixel shaders return display RGB. Convert only their final
// colour, before hardware fog, alpha testing and blending. The original program,
// texture coordinates, discard instructions and alpha channel stay intact.
inline unsigned LinearOutput(std::span<DWORD> code, unsigned n) noexcept {
    if(n < 3 || n > code.size() || code.size()-n < 7 || code[n-1] != D3DPS_END() ||
       (code.front() >> 16) != 0xffff) return 0;
    const auto major = D3DSHADER_VERSION_MAJOR(code.front());
    const DWORD reg = 0x80000000u;
    DWORD temp = reg;
    if(major == 2 || major == 3) {
        // Redirect oC0 into a spare temporary. Refuse multiple render targets,
        // control flow and incomplete outputs. Let the device validate slot limits.
        DWORD used = 0, mask = 0;
        auto walk = [&](bool replace) {
            for(unsigned i=1; i<n-1;) {
                const DWORD op = code[i] & D3DSI_OPCODE_MASK;
                if(op == D3DSIO_COMMENT) {
                    i += 1 + ((code[i] & D3DSI_COMMENTSIZE_MASK) >> D3DSI_COMMENTSIZE_SHIFT);
                    if(i>n-1) return false;
                    continue;
                }
                const unsigned count = (code[i] & D3DSI_INSTLENGTH_MASK) >> D3DSI_INSTLENGTH_SHIFT;
                if(i+count >= n-1 || op == D3DSIO_END || (op >= D3DSIO_CALL && op <= D3DSIO_LABEL) ||
                   (op >= D3DSIO_REP && op <= D3DSIO_BREAKC) || op == D3DSIO_BREAKP ||
                   (code[i] & D3DSHADER_INSTRUCTION_PREDICATED)) return false;
                if(op != D3DSIO_DEF && op != D3DSIO_DEFI && op != D3DSIO_DEFB && op != D3DSIO_DCL) {
                    for(unsigned j=1; j<=count; ++j) {
                        auto& t = code[i+j];
                        const auto type = ((t & D3DSP_REGTYPE_MASK) >> D3DSP_REGTYPE_SHIFT) |
                                          ((t & D3DSP_REGTYPE_MASK2) >> D3DSP_REGTYPE_SHIFT2);
                        const auto slot = t & D3DSP_REGNUM_MASK;
                        if(type == D3DSPR_TEMP && slot < 32) used |= 1u << slot;
                        if(type != D3DSPR_COLOROUT) continue;
                        if(j != 1 || slot) return false;
                        mask |= t & D3DSP_WRITEMASK_ALL;
                        if(replace) t = (t & ~(D3DSP_REGTYPE_MASK|D3DSP_REGTYPE_MASK2|D3DSP_REGNUM_MASK)) | temp;
                    }
                }
                i += 1+count;
            }
            return true;
        };
        if(!walk(false) || mask != D3DSP_WRITEMASK_ALL || used == 0xffffffff) return 0;
        unsigned slot = 0;
        while(used & (1u<<slot)) ++slot;
        temp |= slot;
        if(!walk(true)) return 0;
    } else if(major != 1 || D3DSHADER_VERSION_MINOR(code.front()) > 4) return 0;
    // Shader model 1 writes r0 directly and has no instruction length field.
    --n;
    code[n++] = D3DSIO_MUL | (major == 1 ? 0u : 3u << D3DSI_INSTLENGTH_SHIFT);
    code[n++] = temp | D3DSP_WRITEMASK_0 | D3DSP_WRITEMASK_1 | D3DSP_WRITEMASK_2;
    code[n++] = temp | D3DSP_NOSWIZZLE;
    code[n++] = temp | D3DSP_NOSWIZZLE;
    if(major != 1) {
        code[n++] = D3DSIO_MOV | (2u << D3DSI_INSTLENGTH_SHIFT);
        code[n++] = reg | D3DSP_WRITEMASK_ALL | ((DWORD(D3DSPR_COLOROUT) << D3DSP_REGTYPE_SHIFT) & D3DSP_REGTYPE_MASK) |
                    ((DWORD(D3DSPR_COLOROUT) << D3DSP_REGTYPE_SHIFT2) & D3DSP_REGTYPE_MASK2);
        code[n++] = temp | D3DSP_NOSWIZZLE;
    }
    code[n++] = D3DPS_END();
    return n;
}
} // namespace rf1vr::hdr
