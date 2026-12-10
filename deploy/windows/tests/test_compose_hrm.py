"""Render the real Compose inputs; never contact a Docker daemon or start services."""
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[3]
SRC = ROOT / 'src'


class HrmComposeTests(unittest.TestCase):
    def render(self, integrated=False, baseline=False):
        with tempfile.TemporaryDirectory() as tmp:
            tmp = Path(tmp)
            env_file = tmp / 'synthetic.env'
            env_file.write_text((SRC / '.env.production.example').read_text())
            production = SRC / 'docker-compose.production.yml'
            if baseline:
                production = tmp / 'before.yml'
                production.write_bytes((Path(__file__).with_name('fixtures') / 'windows-production-before-hrm.yml').read_bytes())
            environment = {k: v for k, v in os.environ.items()
                           if not k.startswith(('GOS_HRM_', 'COMPOSE_'))}
            if integrated:
                environment.update({
                    'GOS_HRM_ENABLED': 'true', 'GOS_HRM_SERVICE_SECRET': 's' * 64,
                    'GOS_HRM_SESSION_SECRET': 't' * 64,
                    'GOS_HRM_PORTAL_ORIGIN': 'https://hrm.example.test',
                    'GOS_HRM_CANDIDATE_ORIGIN': 'https://careers.example.test',
                    'GOS_HRM_MEETING_ORIGIN': 'https://meet.goserp.co.uk',
                    'GOS_HRM_ADDITIONAL_ORIGINS': ',https://hrm.example.test,https://careers.example.test',
                })
            command = ['docker', 'compose', '--project-directory', str(SRC),
                       '--env-file', str(env_file), '-p', 'gosmeet-render-only',
                       '-f', str(SRC / 'docker-compose.yml'),
                       '-f', str(SRC / 'docker-compose.override.yml'), '-f', str(production),
                       'config', '--format', 'json']
            result = subprocess.run(command, env=environment, capture_output=True, timeout=30)
            self.assertEqual(result.returncode, 0, result.stderr.decode()[:1000])
            return json.loads(result.stdout)['services']

    def test_original_windows_deployment_omits_the_bridge_even_when_inputs_exist(self):
        services = self.render(integrated=True, baseline=True)
        self.assertNotIn('HrmIntegration__Enabled', services['strive']['environment'])
        self.assertNotIn('App__HrmPortalOrigin', services['webspa']['environment'])

    def test_protected_settings_reach_api_web_and_exact_cors_parents(self):
        services = self.render(integrated=True)
        api = services['strive']['environment']
        self.assertEqual(api['HrmIntegration__Enabled'], 'true')
        self.assertEqual(api['HrmIntegration__ServiceSecret'], 's' * 64)
        self.assertEqual(api['HrmIntegration__SessionSecret'], 't' * 64)
        self.assertEqual(api['HrmIntegration__PortalOrigin'], 'https://hrm.example.test')
        self.assertEqual(api['HrmIntegration__CandidatePortalOrigin'], 'https://careers.example.test')
        self.assertEqual(api['HrmIntegration__MeetingOrigin'], 'https://meet.goserp.co.uk')
        self.assertEqual(api['Cors__AllowedOrigins'].split(','),
                         ['https://meet.goserp.co.uk', 'https://hrm.example.test', 'https://careers.example.test'])
        web = services['webspa']['environment']
        self.assertEqual(web['App__HrmPortalOrigin'], 'https://hrm.example.test')
        self.assertEqual(web['App__HrmCandidatePortalOrigin'], 'https://careers.example.test')
        self.assertEqual(api['MongoDb__ConnectionString'], 'mongodb://nosqldata')
        self.assertEqual(api['RabbitMq__RabbitMq__Host'], 'amqp://rabbitmq')

    def test_standalone_installation_keeps_bridge_off(self):
        services = self.render()
        self.assertEqual(services['strive']['environment']['HrmIntegration__Enabled'], 'false')
        self.assertEqual(services['strive']['environment']['Cors__AllowedOrigins'], 'https://meet.goserp.co.uk')


if __name__ == '__main__':
    unittest.main()
