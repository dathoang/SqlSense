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

        [Theory]
        [InlineData("4000", 4000)]
        [InlineData("99999999999", 600000)]
        [InlineData("700000", 600000)]
        [InlineData("0", 0)]
        [InlineData("-1", 0)]
        [InlineData("-5", 0)]
        [InlineData(" 5", 0)]
        [InlineData("1e3", 0)]
        [InlineData("", 0)]
        [InlineData(null, 0)]
        public void The_self_check_hold_is_a_positive_capped_number_or_nothing(string text, int expected)
        {
            Assert.Equal(expected, SqlSense.App.Views.SelfCheck.HoldMilliseconds(text));
        }

        [Theory]
        [InlineData("software", "software")]
        [InlineData("GLX", "glx")]
        [InlineData("egl", "egl")]
        [InlineData("vulkan", "vulkan")]
        [InlineData("auto", "auto")]
        [InlineData("opengl", "auto")]
        [InlineData("", "auto")]
        [InlineData(null, "auto")]
        public void The_self_check_reports_the_rendering_asked_for(string text, string expected)
        {
            Assert.Equal(expected, SqlSense.App.Views.SelfCheck.RenderingMode(text));
        }
    }
}
