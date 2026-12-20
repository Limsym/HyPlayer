package io.github.limsym.hyplayer

import android.view.Window
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.*
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.scale
import androidx.compose.ui.graphics.vector.PathParser
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.net.toUri
import androidx.core.view.WindowCompat
import coil3.compose.AsyncImage
import io.github.limsym.hyplayer.data.Appearance

private val Day = lightColorScheme(
    primary = Color(0xFF006A70), onPrimary = Color.White, primaryContainer = Color(0xFFC4EEE9),
    onPrimaryContainer = Color(0xFF004949), secondary = Color(0xFF456368),
    secondaryContainer = Color(0xFFE3EFEE), onSecondaryContainer = Color(0xFF13464A),
    background = Color(0xFFF7F9F9), onBackground = Color(0xFF142427),
    surface = Color(0xFFF7F9F9), onSurface = Color(0xFF142427),
    surfaceContainerLowest = Color.White, surfaceContainerLow = Color(0xFFF0F4F4),
    surfaceContainer = Color(0xFFEBF1F1), surfaceContainerHigh = Color(0xFFE3EBEB),
    surfaceContainerHighest = Color(0xFFDCE6E6), surfaceVariant = Color(0xFFE6EDED),
    onSurfaceVariant = Color(0xFF53666A), outline = Color(0xFF839599), outlineVariant = Color(0xFFD5DFE0),
    inverseSurface = Color(0xFF203638), inverseOnSurface = Color.White, inversePrimary = Color(0xFF8ADCD8),
)

private val Night = darkColorScheme(
    primary = Color(0xFF81D9D3), onPrimary = Color(0xFF043537), primaryContainer = Color(0xFF124B4F),
    onPrimaryContainer = Color(0xFFC2F6F1), secondary = Color(0xFFB4CBCE),
    secondaryContainer = Color(0xFF253D40), onSecondaryContainer = Color(0xFFB8E9E6),
    background = Color(0xFF0F171A), onBackground = Color(0xFFE8F1F1),
    surface = Color(0xFF0F171A), onSurface = Color(0xFFE8F1F1),
    surfaceContainerLowest = Color(0xFF182326), surfaceContainerLow = Color(0xFF182326),
    surfaceContainer = Color(0xFF1F2C30), surfaceContainerHigh = Color(0xFF27383D),
    surfaceContainerHighest = Color(0xFF33474B), surfaceVariant = Color(0xFF293D42),
    onSurfaceVariant = Color(0xFFA8BBBE), outline = Color(0xFF85989B), outlineVariant = Color(0xFF34464B),
    inverseSurface = Color(0xFFD8E8E8), inverseOnSurface = Color(0xFF142427), inversePrimary = Color(0xFF006A70),
)

val LocalNight = staticCompositionLocalOf { false }
val tones: ColorScheme @Composable get() = MaterialTheme.colorScheme

@Composable
fun PlayerTheme(appearance: Appearance, window: Window, content: @Composable () -> Unit) {
    val dark = when (appearance) {
        Appearance.SYSTEM -> isSystemInDarkTheme()
        Appearance.DARK -> true
        Appearance.LIGHT -> false
    }
    SideEffect {
        val system = WindowCompat.getInsetsController(window, window.decorView)
        system.isAppearanceLightStatusBars = !dark
        system.isAppearanceLightNavigationBars = !dark
    }
    CompositionLocalProvider(LocalNight provides dark) {
        MaterialTheme(colorScheme = if (dark) Night else Day, content = content)
    }
}

enum class Mark(val path: String, val fill: Boolean = false) {
    Library("M4 5v14M8 4v15M12 7v12m3-14 5 13"),
    Map("M3 4Q3 3 4 3H10V13H3ZM14 3H20Q21 3 21 4V8H14ZM14 12H21V20Q21 21 20 21H14ZM3 17H10V21H4Q3 21 3 20Z"),
    Person("M16 7.5A4 4 0 1 1 8 7.5A4 4 0 1 1 16 7.5ZM4 20C4 12 20 12 20 20"),
    Search("M17 10A7 7 0 1 1 3 10A7 7 0 1 1 17 10ZM15 15L21 21"),
    Back("M14.5 5L7.5 12L14.5 19"), Down("M5 9L12 16L19 9"), More("M9 5L16 12L9 19"),
    Options("M12 4.7V5M12 11.7V12M12 18.7V19"),
    Plus("M12 4V20M4 12H20"), Close("M6 6L18 18M6 18L18 6"),
    Folder("M3 6Q3 5 4 5H9L11 8H20Q21 8 21 9V18Q21 19 20 19H4Q3 19 3 18ZM3 10H21"),
    Link("M10 13Q8 11 11 8L14 5C18 1 23 7 19 11L17 13M14 11Q16 13 13 16L10 19C6 23 1 17 5 13L7 11"),
    Music("M9 17V6L20 3V14M9 17A3.25 2.75 0 1 1 2.5 17A3.25 2.75 0 1 1 9 17M20 14A3.25 2.75 0 1 1 13.5 14A3.25 2.75 0 1 1 20 14"),
    Play("M6 4.4Q6 3 7.4 3.8L20 11.2Q21.4 12 20 12.8L7.4 20.2Q6 21 6 19.6Z", true),
    Pause("M5 4H10V20H5ZM14 4H19V20H14Z", true),
    Next("M4 5L15 12L4 19ZM16 5H19V19H16Z", true),
    Previous("M20 5L9 12L20 19ZM5 5H8V19H5Z", true),
    Queue("M3 5H21M3 11H14M3 17H11M16 14L21 17L16 20Z"),
    Shuffle("M3 6H6C11 6 13 18 18 18H21M17.5 14.5L21 18L17.5 21.5M3 18H6Q8 18 10 15M14 9Q16 6 18 6H21M17.5 2.5L21 6L17.5 9.5"),
    Repeat("M3 12V9Q3 6 6 6H20L17 3M21 12V15Q21 18 18 18H4L7 21"),
    One("M3 12V9Q3 6 6 6H20L17 3M21 12V15Q21 18 18 18H4L7 21M10.5 11L12.5 9.5V14.5"),
    Order("M4 6H20M4 12H20M4 18H20L17 15M20 18L17 21"),
    Check("M4 12L10 18L20 6"), Clock("M21 12A9 9 0 1 1 3 12A9 9 0 1 1 21 12M12 7V12L16 14"),
    Reload("M20 9A8.5 8.5 0 1 0 20 15M20 4V9H15"),
    Tune("M3 6H8M12 6H21M3 12H14M18 12H21M3 18H6M10 18H21M8 4V8M16 10V14M8 16V20"),
    Lyric("M5 4H19Q21 4 21 6V16Q21 18 19 18H11L6 21V18H5Q3 18 3 16V6Q3 4 5 4ZM7 9H17M7 13H14"),
    List("M4 6H6M10 6H20M4 12H6M10 12H20M4 18H6M10 18H20"),
    Disc("M21 12A9 9 0 1 1 3 12A9 9 0 1 1 21 12M15 12A3 3 0 1 1 9 12A3 3 0 1 1 15 12"),
    Edit("M4 16L16 4Q17 3 18 4L20 6Q21 7 20 8L8 20L3 21ZM14 6L18 10"),
    Equalizer("M4 10V15M9 5V19M14 8V16M19 4V19"),
    Up("M12 17V4M6 10L12 4L18 10M4 17V20H20V17"),
    Download("M12 3V16M6 10L12 16L18 10M4 17V20H20V17"),
    Info("M21 12A9 9 0 1 1 3 12A9 9 0 1 1 21 12M12 11V16M12 7.7V8"),
}

@Composable
fun Symbol(mark: Mark, size: Dp = 24.dp, color: Color = LocalContentColor.current, label: String? = null) {
    val outline = remember(mark) { PathParser().parsePathString(mark.path).toPath() }
    val accessibility = if (label == null) Modifier else Modifier.semantics { contentDescription = label }
    Canvas(Modifier.size(size).then(accessibility)) {
        scale(this.size.minDimension / 24f, pivot = Offset.Zero) {
            if (mark.fill) drawPath(outline, color)
            else drawPath(outline, color, style = Stroke(1.85f, cap = StrokeCap.Round, join = StrokeJoin.Round))
        }
    }
}

@Composable
fun Action(mark: Mark, label: String, enabled: Boolean = true, tint: Color = tones.onSurface,
           size: Dp = 24.dp, onClick: () -> Unit) {
    IconButton(enabled = enabled, onClick = onClick) {
        Symbol(mark, size, if (enabled) tint else tint.copy(alpha = .3f), label)
    }
}

@Composable
fun TitleBar(title: String, back: (() -> Unit)? = null, end: @Composable RowScope.() -> Unit = {}) {
    Row(Modifier.fillMaxWidth().padding(end = 10.dp, start = if (back == null) 22.dp else 4.dp)
        .heightIn(min = 62.dp), verticalAlignment = Alignment.CenterVertically) {
        if (back != null) Action(Mark.Back, "返回", onClick = back)
        Text(title, Modifier.weight(1f), fontSize = if (back == null) 26.sp else 20.sp,
            fontWeight = FontWeight.Bold, maxLines = 1, overflow = TextOverflow.Ellipsis)
        end()
    }
}

@Composable
fun SectionTitle(text: String, action: String? = null, click: () -> Unit = {}) {
    Row(Modifier.fillMaxWidth().padding(start = 22.dp, end = 10.dp, top = 10.dp).heightIn(min = 46.dp),
        verticalAlignment = Alignment.CenterVertically) {
        Text(text, Modifier.weight(1f), fontSize = 18.sp, fontWeight = FontWeight.SemiBold)
        if (action != null) TextButton(onClick = click) { Text(action); Symbol(Mark.More, 16.dp) }
    }
}

@Composable
fun Subtle(text: String, modifier: Modifier = Modifier, lines: Int = Int.MAX_VALUE) {
    Text(text, modifier, color = tones.onSurfaceVariant, fontSize = 13.sp, lineHeight = 20.sp,
        maxLines = lines, overflow = TextOverflow.Ellipsis)
}

@Composable
fun NoticeRow(message: String, action: String? = null, onClick: () -> Unit = {}) {
    Row(Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 6.dp)
        .background(tones.secondaryContainer, RoundedCornerShape(14.dp)).padding(horizontal = 14.dp, vertical = 8.dp),
        verticalAlignment = Alignment.CenterVertically) {
        Text(message, Modifier.weight(1f), color = tones.onSecondaryContainer, fontSize = 13.sp, lineHeight = 20.sp)
        if (action != null) TextButton(onClick = onClick) { Text(action) }
    }
}

internal val palettes = listOf(
    listOf(Color(0xFF0F535F), Color(0xFF31A9B7), Color(0xFFA7F3D5)),
    listOf(Color(0xFF762E48), Color(0xFFE9706F), Color(0xFFFFD1A1)),
    listOf(Color(0xFF32336F), Color(0xFF756BCB), Color(0xFFE5BAFF)),
    listOf(Color(0xFF754519), Color(0xFFDD8B44), Color(0xFFFFE7A2)),
    listOf(Color(0xFF234D43), Color(0xFF52AB89), Color(0xFFD4F5B2)),
    listOf(Color(0xFF274B81), Color(0xFF498ACD), Color(0xFF9AE4F6)),
)

@Composable
fun DiscArt(modifier: Modifier, seed: String, background: Boolean = true) {
    val palette = palettes[Math.floorMod(seed.hashCode(), palettes.size)]
    Canvas(modifier) {
        val r = size.minDimension * if (background) .40f else .495f
        if (background) {
            drawRect(Brush.linearGradient(palette))
            drawCircle(Color.White.copy(.10f), r * 1.9f, Offset(0f, size.height))
        }
        drawCircle(Color.Black.copy(.16f), r, center + Offset(r * .04f, r * .07f))
        drawCircle(Brush.sweepGradient(listOf(Color(0xFF13232E), Color(0xFF40505F), Color(0xFF101923),
            Color(0xFF0C141D), Color(0xFF414D59), Color(0xFF13232E)), center), r)
        for (i in 0..16) drawCircle(Color.White.copy(if (i % 4 == 0) .13f else .065f),
            r * (.40f + i * .035f), style = Stroke(r * .008f))
        drawCircle(Brush.linearGradient(palette.drop(1)), r * .365f)
        drawCircle(palette[0].copy(.3f), r * .31f, style = Stroke(r * .008f))
        drawCircle(Color(0xFF14242A), r * .062f)
        drawCircle(Color.White.copy(.75f), r * .046f)
    }
}

@Composable
fun Artwork(title: String, image: String?, modifier: Modifier, corner: Dp = 12.dp, pixels: Int = 160) {
    Box(modifier.clip(RoundedCornerShape(corner))) {
        DiscArt(Modifier.fillMaxSize(), title)
        if (!image.isNullOrBlank()) {
            val model = remember(image, pixels) {
                UriForCover(image, pixels)
            }
            if (model != null) AsyncImage(model, null, Modifier.fillMaxSize(), contentScale = ContentScale.Crop)
        }
    }
}

private fun UriForCover(url: String, width: Int): String? {
    val uri = url.toUri()
    if (uri.scheme != "https" || uri.host?.endsWith(".music.126.net") != true || uri.userInfo != null) return null
    return uri.buildUpon().appendQueryParameter("param", "${width}y$width").build().toString()
}

@Composable
fun SettingRow(mark: Mark, title: String, text: String = "", onClick: () -> Unit) {
    Row(Modifier.fillMaxWidth().clickable(onClick = onClick).padding(horizontal = 18.dp, vertical = 14.dp),
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(13.dp)) {
        Symbol(mark, 21.dp, tones.primary)
        Text(title, Modifier.weight(1f), fontSize = 15.sp)
        if (text.isNotEmpty()) Subtle(text, Modifier.widthIn(max = 128.dp), 1)
        Symbol(Mark.More, 16.dp, tones.onSurfaceVariant)
    }
}
