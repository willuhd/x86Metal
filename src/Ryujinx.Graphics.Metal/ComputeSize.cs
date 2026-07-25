namespace Ryujinx.Graphics.Metal
{
    readonly struct ComputeSize
    {
        public readonly int X;
        public readonly int Y;
        public readonly int Z;

        public ComputeSize(int x, int y, int z)
        {
            X = x;
            Y = y;
            Z = z;
        }
    }
}