namespace AO2DCLauncher;

public static class MaskPixels
{
    // Premultiplied BGRA32, equal-sized buffers. No unpremultiplication or color fringes.
    public static void Erase(Span<byte> pixels,ReadOnlySpan<byte> mask)
    {
        if(pixels.Length!=mask.Length||pixels.Length%4!=0)throw new ArgumentException("Mismatched BGRA buffers.");
        for(int i=0;i<pixels.Length;i+=4)
        {
            int remain=255-mask[i+3];
            for(int j=0;j<4;j++)pixels[i+j]=(byte)((pixels[i+j]*remain+127)/255);
        }
    }
}

