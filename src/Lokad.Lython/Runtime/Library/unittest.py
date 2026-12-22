# Executed as a builtin in an isolated module namespace. The runtime supplies
# SkipTest so its exception identity participates in native exception matching.


def skip(reason):
    def decorate(test):
        if not isinstance(test, type):
            def skipped(*args, **kwargs):
                raise SkipTest(reason)
            skipped.__name__ = test.__name__
            skipped.__wrapped__ = test
            test = skipped
        test.__unittest_skip__ = True
        test.__unittest_skip_why__ = reason
        return test

    # A bare @skip receives the function itself instead of a reason.
    if type(reason) is type(decorate):
        test = reason
        reason = ""
        return decorate(test)
    return decorate


def _exception_type(expected):
    if isinstance(expected, tuple):
        return all(_exception_type(item) for item in expected)
    return isinstance(expected, type) and issubclass(expected, BaseException)


class _Raises:
    def __init__(self, case, expected, msg):
        if not _exception_type(expected):
            raise TypeError("assertRaises() arg 1 must be an exception type or tuple of exception types")
        self.case = case
        self.expected = expected
        self.msg = msg
        self.callable_name = None

    def __enter__(self):
        return self

    def __exit__(self, kind, value, trace):
        if kind is None:
            name = getattr(self.expected, "__name__", None) or str(self.expected)
            message = name + " not raised"
            if self.callable_name is not None:
                message += " by " + self.callable_name
            self.case._fail(message, self.msg)
        if not isinstance(value, self.expected):
            return False
        self.exception = value
        return True


def _safe_repr(value):
    # A broken display method must not replace an assertion failure.
    try:
        return repr(value)
    except Exception:
        return object.__repr__(value)


class TestCase:
    failureException = AssertionError
    longMessage = True

    def __init__(self, methodName="runTest"):
        self._testMethodName = methodName

    def id(self):
        cls = type(self)
        return cls.__module__ + "." + cls.__qualname__ + "." + self._testMethodName

    def __str__(self):
        return self._testMethodName + " (" + self.id() + ")"

    def setUp(self):
        pass

    def tearDown(self):
        pass

    def skipTest(self, reason):
        raise SkipTest(reason)

    def fail(self, msg=None):
        raise self.failureException(msg)

    def _fail(self, standard, msg):
        if not self.longMessage:
            self.fail(msg or standard)
        self.fail(standard if msg is None else standard + " : " + str(msg))

    def assertEqual(self, first, second, msg=None):
        if not first == second:
            self._fail(_safe_repr(first) + " != " + _safe_repr(second), msg)

    def assertNotEqual(self, first, second, msg=None):
        if not first != second:
            self._fail(_safe_repr(first) + " == " + _safe_repr(second), msg)

    def assertTrue(self, expr, msg=None):
        if not expr:
            self._fail(_safe_repr(expr) + " is not true", msg)

    def assertFalse(self, expr, msg=None):
        if expr:
            self._fail(_safe_repr(expr) + " is not false", msg)

    def assertIs(self, expr1, expr2, msg=None):
        if expr1 is not expr2:
            self._fail(_safe_repr(expr1) + " is not " + _safe_repr(expr2), msg)

    def assertIsNot(self, expr1, expr2, msg=None):
        if expr1 is expr2:
            self._fail("unexpectedly identical: " + _safe_repr(expr1), msg)

    def assertIsNone(self, obj, msg=None):
        if obj is not None:
            self._fail(_safe_repr(obj) + " is not None", msg)

    def assertIsNotNone(self, obj, msg=None):
        if obj is None:
            self._fail("unexpectedly None", msg)

    def assertIn(self, member, container, msg=None):
        if member not in container:
            self._fail(_safe_repr(member) + " not found in " + _safe_repr(container), msg)

    def assertNotIn(self, member, container, msg=None):
        if member in container:
            self._fail(_safe_repr(member) + " unexpectedly found in " + _safe_repr(container), msg)

    def assertAlmostEqual(self, first, second, places=None, msg=None, delta=None):
        if first == second:
            return
        if delta is not None and places is not None:
            raise TypeError("specify delta or places not both")
        diff = abs(first - second)
        if delta is None:
            if places is None:
                places = 7
            if round(diff, places) == 0:
                return
            tolerance = _safe_repr(places) + " places"
        else:
            if diff <= delta:
                return
            tolerance = _safe_repr(delta) + " delta"
        self._fail(_safe_repr(first) + " != " + _safe_repr(second) + " within " + tolerance + " (" + _safe_repr(diff) + " difference)", msg)

    def assertNotAlmostEqual(self, first, second, places=None, msg=None, delta=None):
        if delta is not None and places is not None:
            raise TypeError("specify delta or places not both")
        diff = abs(first - second)
        if delta is None:
            if places is None:
                places = 7
            if not first == second and round(diff, places) != 0:
                return
            tolerance = _safe_repr(places) + " places"
        else:
            if not first == second and diff > delta:
                return
            tolerance = _safe_repr(delta) + " delta (" + _safe_repr(diff) + " difference)"
        self._fail(_safe_repr(first) + " == " + _safe_repr(second) + " within " + tolerance, msg)

    def assertRaises(self, expected_exception, *args, **kwargs):
        if not args:
            msg = kwargs.pop("msg", None)
            if kwargs:
                raise TypeError("unexpected keyword argument to assertRaises()")
            return _Raises(self, expected_exception, msg)
        context = _Raises(self, expected_exception, None)
        function = args[0]
        context.callable_name = getattr(function, "__name__", None) or str(function)
        with context:
            function(*args[1:], **kwargs)


def _text(value):
    try:
        return str(value)
    except Exception:
        return "<unprintable " + type(value).__name__ + ">"


class _Result:
    def __init__(self, verbosity):
        self.testsRun = 0
        self.failures = []
        self.errors = []
        self.skipped = []
        self._verbosity = verbosity

    def wasSuccessful(self):
        return not self.failures and not self.errors

    def _progress(self, case, symbol, label):
        if self._verbosity > 1:
            _stderr.write(str(case) + " ... " + label + "\n")
        elif self._verbosity:
            _stderr.write(symbol)

    def _skip(self, case, reason):
        self.skipped.append((case, reason))
        self._progress(case, "s", "skipped " + _safe_repr(reason))

    def _problem(self, case, error):
        detail = type(error).__name__ + ": " + _text(error)
        if isinstance(error, case.failureException):
            self.failures.append((case, detail))
            self._progress(case, "F", "FAIL")
        else:
            self.errors.append((case, detail))
            self._progress(case, "E", "ERROR")

    def _invoke(self, case, method):
        try:
            method()
        except KeyboardInterrupt:
            raise
        except SkipTest as error:
            self._skip(case, _text(error))
        except BaseException as error:
            self._problem(case, error)
        else:
            return True
        return False

    def _run(self, case):
        self.testsRun += 1
        method = getattr(case, case._testMethodName)
        for target in (type(case), method):
            if getattr(target, "__unittest_skip__", False):
                self._skip(case, getattr(target, "__unittest_skip_why__", ""))
                return
        if self._invoke(case, case.setUp):
            passed = self._invoke(case, method)
            if self._invoke(case, case.tearDown) and passed:
                self._progress(case, ".", "ok")

    def _report(self):
        if self._verbosity:
            _stderr.write("\n")
        for label, entries in (("ERROR", self.errors), ("FAIL", self.failures)):
            for case, detail in entries:
                _stderr.write("=" * 70 + "\n" + label + ": " + str(case) + "\n" + "-" * 70 + "\n" + detail + "\n\n")
        noun = " test" if self.testsRun == 1 else " tests"
        _stderr.write("-" * 70 + "\nRan " + str(self.testsRun) + noun + "\n\n")
        counts = []
        for label, entries in (("failures", self.failures), ("errors", self.errors), ("skipped", self.skipped)):
            if entries:
                counts.append(label + "=" + str(len(entries)))
        status = "OK" if self.wasSuccessful() else "FAILED"
        if not self.testsRun:
            status = "NO TESTS RAN"
        if counts:
            status += " (" + ", ".join(counts) + ")"
        _stderr.write(status + "\n")
        _stderr.flush()


def _is_case(cls):
    return isinstance(cls, type) and issubclass(cls, TestCase) and cls is not TestCase


class _LoadFailure(TestCase):
    # No exception during loading counts as a failed test assertion.
    failureException = ()

    def __init__(self, name, error):
        self._testMethodName = "_raise_error"
        self._name = name
        self._error = error

    def id(self):
        return self._name

    def __str__(self):
        return self._name

    def _raise_error(self):
        raise self._error


def _class_cases(cls, method=None):
    if hasattr(cls, "setUpClass") or hasattr(cls, "tearDownClass"):
        raise TypeError("class fixtures are unsupported")
    if method is not None:
        if not callable(getattr(cls, method)):
            raise TypeError("selected test is not callable")
        return [cls(method)]
    names = [name for name in dir(cls) if name.startswith("test") and callable(getattr(cls, name))]
    if not names and hasattr(cls, "runTest"):
        names = ["runTest"]
    return [cls(name) for name in names]


def _module_cases(namespace):
    if any(name in namespace for name in ("load_tests", "setUpModule", "tearDownModule")):
        raise TypeError("module fixtures and custom loaders are unsupported")
    cases = []
    for name in sorted(namespace):
        cls = namespace[name]
        if _is_case(cls):
            cases.extend(_class_cases(cls))
    return cases


def _select(namespace, name, expected_file):
    parts = name.split(".")
    if namespace is None:
        module = parts.pop(0)
        namespace = vars(_load(module))
        if expected_file is not None and namespace.get("__file__") != expected_file:
            raise ImportError("import did not resolve to " + expected_file)
        if not parts:
            return _module_cases(namespace)
    cls = namespace[parts[0]]
    if not _is_case(cls) or len(parts) > 2:
        raise TypeError("expected a TestCase class or method")
    return _class_cases(cls, parts[1] if len(parts) == 2 else None)


def _cases(module, names):
    files = None
    if module is None:
        namespace = None
        if not names or names == ["discover"]:
            files = _discover()
            names = sorted(files)
    else:
        if module == "__main__":
            namespace = _main_namespace()
        elif isinstance(module, str):
            namespace = vars(_load(module))
        else:
            namespace = vars(module)
        if not names:
            return _module_cases(namespace)
    cases = []
    for name in names:
        try:
            cases.extend(_select(namespace, name, None if files is None else files[name]))
        except KeyboardInterrupt:
            raise
        except BaseException as error:
            cases.append(_LoadFailure(name, error))
    return cases


class _Program:
    def __init__(self, cases, verbosity):
        self.result = _Result(verbosity)
        for case in cases:
            self.result._run(case)
        self.result._report()


def main(module="__main__", defaultTest=None, argv=None, *, exit=True, verbosity=1):
    names = []
    if argv is None:
        argv = _argv
    for arg in argv[1:]:
        if arg in ("-v", "--verbose"):
            verbosity = 2
        elif arg in ("-q", "--quiet"):
            verbosity = 0
        elif not arg.startswith("-"):
            names.append(arg)
        else:
            _stderr.write("unittest: unsupported argument: " + arg + "\n")
            raise SystemExit(2)
    if not names and defaultTest is not None:
        names = [defaultTest] if isinstance(defaultTest, str) else list(defaultTest)
    try:
        cases = _cases(module, names)
    except KeyboardInterrupt:
        raise
    except BaseException as error:
        cases = [_LoadFailure(_text(module), error)]
    program = _Program(cases, verbosity)
    if exit:
        if not program.result.wasSuccessful():
            raise SystemExit(1)
        if not program.result.testsRun:
            raise SystemExit(5)
        raise SystemExit(0)
    return program
