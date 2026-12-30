package io.github.thomaslaich.nsmithy.codegen.core;

import static org.junit.jupiter.api.Assertions.assertEquals;

import java.util.List;
import org.junit.jupiter.api.Test;

class GeneratedCodeFormatterTest {

  @Test
  void turnsOffDotnetTelemetry() {
    ProcessBuilder process = GeneratedCodeFormatter.process(List.of("dotnet", "csharpier"));

    assertEquals("1", process.environment().get("DOTNET_CLI_TELEMETRY_OPTOUT"));
  }
}
