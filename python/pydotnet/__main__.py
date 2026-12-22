"""Command line tools for pydotnet.

    python -m pydotnet stubgen ASSEMBLY [-o DIRECTORY]

writes the .pyi stub the PyDotNet source generator produced for ASSEMBLY's [PyExport]
classes, as DIRECTORY/<module>.pyi, so that type checkers and IDEs can see the module.
"""

import argparse
import os
import sys

import pydotnet


def _stubgen(arguments):
    module, text = pydotnet.stub(arguments.assembly)
    os.makedirs(arguments.output, exist_ok=True)
    path = os.path.join(arguments.output, module + ".pyi")
    with open(path, "w", encoding="utf-8", newline="\n") as file:
        file.write(text)
    print(path)
    return 0


def main(argv=None):
    parser = argparse.ArgumentParser(prog="python -m pydotnet")
    commands = parser.add_subparsers(dest="command", required=True)

    stubgen = commands.add_parser("stubgen", help="write the .pyi stub of an exporting assembly")
    stubgen.add_argument("assembly", help="path to the .NET assembly")
    stubgen.add_argument("-o", "--output", default=".", help="directory to write the stub into")
    stubgen.set_defaults(handler=_stubgen)

    arguments = parser.parse_args(argv)
    return arguments.handler(arguments)


if __name__ == "__main__":
    sys.exit(main())
