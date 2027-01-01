using Avalonia;
using Xunit;

namespace SqlSense.App.Tests
{
    public class RenderingTests
    {
        [Fact]
        public void The_rendering_switch_names_a_mode_and_falls_back_to_software()
        {
            Assert.Equal(new[] { X11RenderingMode.Software }, Program.X11Rendering("software"));
            Assert.Equal(new[] { X11RenderingMode.Egl, X11RenderingMode.Software }, Program.X11Rendering(" EGL "));
            Assert.Equal(new[] { X11RenderingMode.Glx, X11RenderingMode.Software }, Program.X11Rendering("glx"));
            Assert.Equal(new[] { X11RenderingMode.Vulkan, X11RenderingMode.Software }, Program.X11Rendering("vulkan"));
        }

        [Fact]
        public void Without_the_switch_the_choice_stays_with_Avalonia()
        {
            Assert.Null(Program.X11Rendering(null));
            Assert.Null(Program.X11Rendering(""));
            Assert.Null(Program.X11Rendering("fast"));
        }
    }
}
