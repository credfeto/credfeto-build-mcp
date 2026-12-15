namespace Credfeto.Build.Core.Tests.Coverage;

internal static class CoberturaSamples
{
    // Two classes in one package; the method-level lines repeat class-level lines, as Microsoft's collector writes them
    public const string ONE_PACKAGE = """
        <?xml version="1.0" encoding="utf-8"?>
        <coverage line-rate="0.6" branch-rate="1" version="1.9" timestamp="1">
          <packages>
            <package name="Example.Core" line-rate="0.6">
              <classes>
                <class name="Example.Core.Alpha" filename="/src/Example.Core/Alpha.cs" line-rate="0.666">
                  <methods>
                    <method name="Run" signature="()">
                      <lines>
                        <line number="10" hits="1" branch="False" />
                        <line number="11" hits="0" branch="False" />
                      </lines>
                    </method>
                  </methods>
                  <lines>
                    <line number="10" hits="1" branch="False" />
                    <line number="11" hits="0" branch="False" />
                    <line number="12" hits="3" branch="False" />
                  </lines>
                </class>
                <class name="Example.Core.Beta" filename="/src/Example.Core/Beta.cs" line-rate="0.5">
                  <lines>
                    <line number="5" hits="2" branch="False" />
                    <line number="6" hits="0" branch="False" />
                  </lines>
                </class>
              </classes>
            </package>
          </packages>
        </coverage>
        """;

    public const string OTHER_PACKAGE = """
        <coverage>
          <packages>
            <package name="Example.Other">
              <classes>
                <class name="Example.Other.Gamma" filename="/src/Example.Other/Gamma.cs">
                  <lines>
                    <line number="1" hits="1" />
                    <line number="2" hits="1" />
                    <line number="3" hits="1" />
                    <line number="4" hits="0" />
                  </lines>
                </class>
              </classes>
            </package>
            <package name="Example.Core">
              <classes>
                <class name="Example.Core.Alpha" filename="/src/Example.Core/Alpha.cs">
                  <lines>
                    <line number="11" hits="4" />
                  </lines>
                </class>
              </classes>
            </package>
          </packages>
        </coverage>
        """;

    // What Vitest's cobertura reporter writes: one package per directory, relative file names, and a sources element
    public const string VITEST = """
        <?xml version="1.0" ?>
        <!DOCTYPE coverage SYSTEM "http://cobertura.sourceforge.net/xml/coverage-04.dtd">
        <coverage lines-valid="5" lines-covered="4" line-rate="0.8" branches-valid="0" branches-covered="0" branch-rate="1" timestamp="1" complexity="0" version="0.1">
          <sources>
            <source>/repo/packages/web</source>
          </sources>
          <packages>
            <package name="main" line-rate="1" branch-rate="1">
              <classes>
                <class name="index.ts" filename="index.ts" line-rate="1" branch-rate="1">
                  <methods/>
                  <lines>
                    <line number="1" hits="1"/>
                    <line number="2" hits="3"/>
                  </lines>
                </class>
              </classes>
            </package>
            <package name="src.util" line-rate="0.6666" branch-rate="1">
              <classes>
                <class name="format.ts" filename="src/util/format.ts" line-rate="0.6666" branch-rate="1">
                  <methods/>
                  <lines>
                    <line number="1" hits="1"/>
                    <line number="2" hits="0"/>
                    <line number="3" hits="2"/>
                  </lines>
                </class>
              </classes>
            </package>
          </packages>
        </coverage>
        """;

    // An install root's report of a run limited to packages/web, with files relative to the install root: Vitest and
    // Jest still report every file their coverage include names, so other workspaces' files appear too
    public const string WORKSPACES = """
        <?xml version="1.0" ?>
        <coverage lines-valid="5" lines-covered="3" line-rate="0.6" version="0.1">
          <packages>
            <package name="packages.web" line-rate="0.6666">
              <classes>
                <class name="a.ts" filename="packages/web/a.ts">
                  <lines>
                    <line number="1" hits="1"/>
                    <line number="2" hits="0"/>
                  </lines>
                </class>
                <class name="b.ts" filename="packages\web\b.ts">
                  <lines>
                    <line number="1" hits="4"/>
                  </lines>
                </class>
              </classes>
            </package>
            <package name="packages.web-admin" line-rate="1">
              <classes>
                <class name="c.ts" filename="packages/web-admin/c.ts">
                  <lines>
                    <line number="1" hits="1"/>
                  </lines>
                </class>
              </classes>
            </package>
            <package name="packages.core" line-rate="0">
              <classes>
                <class name="d.ts" filename="packages/core/d.ts">
                  <lines>
                    <line number="1" hits="0"/>
                  </lines>
                </class>
              </classes>
            </package>
          </packages>
        </coverage>
        """;

    // The same files as WORKSPACES from another run: packages/web/a.ts line 2 and packages/core/d.ts line 1 were hit
    public const string WORKSPACES_OTHER_RUN = """
        <?xml version="1.0" ?>
        <coverage lines-valid="2" lines-covered="2" line-rate="1" version="0.1">
          <packages>
            <package name="packages.web" line-rate="1">
              <classes>
                <class name="a.ts" filename="packages/web/a.ts">
                  <lines>
                    <line number="2" hits="3"/>
                  </lines>
                </class>
              </classes>
            </package>
            <package name="packages.core" line-rate="1">
              <classes>
                <class name="d.ts" filename="packages/core/d.ts">
                  <lines>
                    <line number="1" hits="1"/>
                  </lines>
                </class>
              </classes>
            </package>
          </packages>
        </coverage>
        """;
}
